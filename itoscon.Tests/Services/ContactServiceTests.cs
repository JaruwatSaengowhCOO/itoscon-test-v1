using itoscon.Data;
using itoscon.Models;
using itoscon.Services;
using itoscon.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace itoscon.Tests.Services;

// (4.6) ContactService กับ SQL Server จริง (ทดสอบ SQL ที่ EF สร้างจริง ไม่ใช่ in-memory)
[Collection(DatabaseCollection.Name)]
public class ContactServiceTests(SqlServerFixture sql) : IAsyncLifetime
{
    private string _cs = "";

    // ผังทดสอบ:  boss(100k) → lead(60k) → staff(30k),   other(90k) ไม่เกี่ยวกับสายนี้
    private Contact _boss = null!, _lead = null!, _staff = null!, _other = null!;

    public async Task InitializeAsync()
    {
        _cs = await sql.CreateDatabaseAsync();
        await using var db = SqlServerFixture.CreateContext(_cs);

        _boss = TestData.Person("Boss", 100_000m);
        _other = TestData.Person("Other", 90_000m);
        db.Contacts.AddRange(_boss, _other);
        await db.SaveChangesAsync();

        _lead = TestData.Person("Lead", 60_000m, managerId: _boss.Id);
        db.Contacts.Add(_lead);
        await db.SaveChangesAsync();

        _staff = TestData.Person("Staff", 30_000m, managerId: _lead.Id);
        db.Contacts.Add(_staff);
        await db.SaveChangesAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private (AppDbContext Db, ContactService Service) Create()
    {
        var db = SqlServerFixture.CreateContext(_cs);
        return (db, new ContactService(db));
    }

    // ---------- รายชื่อ / ค้นหา / แบ่งหน้า ----------

    [Fact]
    public async Task GetPage_PagesAndCounts()
    {
        var (db, service) = Create();
        await using var _ = db;

        var page = await service.GetPageAsync(new ContactFilter(Sort: "name"), page: 2, pageSize: 3, SalaryScope.Everyone);

        Assert.Equal(4, page.TotalCount);
        Assert.Equal(2, page.TotalPages);
        Assert.Single(page.Items); // หน้า 2 เหลือ 1 คน
    }

    [Fact]
    public async Task GetPage_SearchMatchesAnyField()
    {
        var (db, service) = Create();
        await using var _ = db;

        var page = await service.GetPageAsync(new ContactFilter(Search: "lead"), 1, 10, SalaryScope.Everyone);

        Assert.Equal(_lead.Id, Assert.Single(page.Items).Id);
    }

    [Fact]
    public async Task GetPage_PageBeyondEnd_IsClampedToLastPage()
    {
        var (db, service) = Create();
        await using var _ = db;

        var page = await service.GetPageAsync(new ContactFilter(), page: 99, pageSize: 10, SalaryScope.Everyone);

        Assert.Equal(1, page.Page);
        Assert.Equal(4, page.Items.Count);
    }

    // ---------- (4.2) เงินเดือน ----------

    [Fact]
    public async Task SalaryScope_Manager_SeesSelfAndWholeSubtree()
    {
        var (db, service) = Create();
        await using var _ = db;

        var scope = await service.GetSalaryScopeAsync(_boss.Id, isAdmin: false);

        Assert.Equal(new[] { _boss.Id, _lead.Id, _staff.Id }.Order(), scope.VisibleIds.Order());
        Assert.False(scope.CanSee(_other.Id));
    }

    [Fact]
    public async Task SalaryScope_Admin_SeesEveryone()
    {
        var (db, service) = Create();
        await using var _ = db;

        var scope = await service.GetSalaryScopeAsync(_staff.Id, isAdmin: true);

        Assert.True(scope.All);
    }

    [Fact]
    public async Task List_HidesSalaryOutsideScope_InTheQueryResult()
    {
        var (db, service) = Create();
        await using var _ = db;
        var scope = await service.GetSalaryScopeAsync(_lead.Id, isAdmin: false);

        var items = (await service.GetPageAsync(new ContactFilter(), 1, 10, scope)).Items;

        var boss = items.Single(i => i.Id == _boss.Id);
        Assert.Null(boss.Salary);
        Assert.False(boss.CanSeeSalary);
        Assert.Equal(60_000m, items.Single(i => i.Id == _lead.Id).Salary);
        Assert.Equal(30_000m, items.Single(i => i.Id == _staff.Id).Salary);
    }

    [Fact]
    public async Task SortBySalary_DoesNotRevealHiddenOrder()
    {
        var (db, service) = Create();
        await using var _ = db;
        var scope = await service.GetSalaryScopeAsync(_staff.Id, isAdmin: false);

        var items = (await service.GetPageAsync(new ContactFilter(Sort: "salary", Desc: true), 1, 10, scope)).Items;

        // เห็นแค่ของตัวเอง → ตัวเองอยู่บนสุด ที่เหลือถูกนับเป็นค่าว่าง เรียงตาม Id (ไม่ใช่ตามเงินเดือนจริง)
        Assert.Equal(_staff.Id, items[0].Id);
        var hidden = items.Skip(1).Select(i => i.Id).ToList();
        Assert.Equal(hidden.Order(), hidden);
    }

    [Fact]
    public async Task SearchBySalaryNumber_DoesNotMatchHiddenSalaries()
    {
        var (db, service) = Create();
        await using var _ = db;
        var scope = await service.GetSalaryScopeAsync(_staff.Id, isAdmin: false);

        var page = await service.GetPageAsync(new ContactFilter(Search: "100000"), 1, 10, scope);

        Assert.Empty(page.Items); // boss มีเงินเดือน 100,000 แต่ staff ไม่มีสิทธิ์เห็น
    }

    [Fact]
    public async Task Details_WithoutPermission_HasNoSalaryAndNoHistory()
    {
        var (db, service) = Create();
        await using var _ = db;
        var scope = await service.GetSalaryScopeAsync(_staff.Id, isAdmin: false);

        var details = await service.GetDetailsAsync(_boss.Id, scope);

        Assert.NotNull(details);
        Assert.Null(details!.Contact.Salary);
        Assert.Empty(details.SalaryHistory);
    }

    // ---------- (4.4) หัวหน้าวนลูปผ่านฐานข้อมูล ----------

    [Fact]
    public async Task WouldCreateCycle_SubordinateAsManager_IsDetected()
    {
        var (db, service) = Create();
        await using var _ = db;

        Assert.True(await service.WouldCreateCycleAsync(_boss.Id, _staff.Id));  // boss → staff → lead → boss
        Assert.False(await service.WouldCreateCycleAsync(_staff.Id, _other.Id)); // ย้าย staff ไปขึ้นกับ other ได้
    }

    [Fact]
    public async Task ValidateReferences_ReportsLoopOnManagerField()
    {
        var (db, service) = Create();
        await using var _ = db;
        var input = await service.GetForEditAsync(_lead.Id);
        input!.ManagerId = _staff.Id;

        var errors = await service.ValidateReferencesAsync(input, _lead.Id);

        Assert.Equal(new FieldError(nameof(Contact.ManagerId), "err.managerLoop"), Assert.Single(errors));
    }

    // ---------- บันทึก ----------

    [Fact]
    public async Task SoftDelete_ManagerHiddenAndSubordinatesLoseManager()
    {
        var (db, service) = Create();
        await using (db)
            Assert.NotNull(await service.SoftDeleteAsync(_lead.Id));

        await using var check = SqlServerFixture.CreateContext(_cs);
        Assert.False(await check.Contacts.AnyAsync(c => c.Id == _lead.Id)); // query filter ซ่อนแล้ว
        Assert.True(await check.Contacts.IgnoreQueryFilters().AnyAsync(c => c.Id == _lead.Id && c.IsDeleted));
        Assert.Null((await check.Contacts.SingleAsync(c => c.Id == _staff.Id)).ManagerId);
    }

    [Fact]
    public async Task Update_WithStaleRowVersion_ReturnsConcurrency()
    {
        var (db1, service1) = Create();
        var (db2, service2) = Create();
        await using var _1 = db1;
        await using var _2 = db2;
        var admin = new EditPermissions(true, true, true, true);

        var formA = await service1.GetForEditAsync(_staff.Id);
        var formB = await service2.GetForEditAsync(_staff.Id);
        formA!.Phone = "0899999999";
        formB!.Phone = "0888888888";

        Assert.Equal(SaveStatus.Ok, (await service1.UpdateAsync(_staff.Id, formA, admin)).Status);
        var second = await service2.UpdateAsync(_staff.Id, formB, admin);

        Assert.Equal(SaveStatus.Concurrency, second.Status);
        Assert.Equal("0899999999", second.Latest!.Phone);
    }

    [Fact]
    public async Task Update_WithoutPermission_KeepsSalaryAndManager()
    {
        var (db, service) = Create();
        await using (db)
        {
            var form = await service.GetForEditAsync(_staff.Id);
            form!.Salary = 999_999m;
            form.ManagerId = null;
            form.FirstName = "Renamed";
            var user = new EditPermissions(CanChangePassword: false, CanSetAdmin: false, CanChangeSalary: false, CanChangeManager: false);

            Assert.Equal(SaveStatus.Ok, (await service.UpdateAsync(_staff.Id, form, user)).Status);
        }

        await using var check = SqlServerFixture.CreateContext(_cs);
        var saved = await check.Contacts.SingleAsync(c => c.Id == _staff.Id);
        Assert.Equal("Renamed", saved.FirstName);
        Assert.Equal(30_000m, saved.Salary);
        Assert.Equal(_lead.Id, saved.ManagerId);
    }

    [Fact]
    public async Task Update_RemovingLastAdmin_IsRejected()
    {
        await using (var db = SqlServerFixture.CreateContext(_cs))
            await db.Contacts.Where(c => c.Id == _boss.Id).ExecuteUpdateAsync(s => s.SetProperty(c => c.IsAdmin, true));

        var (db2, service) = Create();
        await using var _ = db2;
        var form = await service.GetForEditAsync(_boss.Id);
        form!.IsAdmin = false;

        var result = await service.UpdateAsync(_boss.Id, form, new EditPermissions(true, true, true, true));

        Assert.Equal(SaveStatus.LastAdmin, result.Status);
    }

    [Fact]
    public async Task Update_SalaryChange_WritesSalaryHistory()
    {
        var (db, service) = Create();
        await using (db)
        {
            var form = await service.GetForEditAsync(_staff.Id);
            form!.Salary = 33_000m;
            await service.UpdateAsync(_staff.Id, form, new EditPermissions(true, true, true, true));
        }

        await using var check = SqlServerFixture.CreateContext(_cs);
        var last = await check.SalaryHistories.Where(h => h.ContactId == _staff.Id)
            .OrderByDescending(h => h.Id).FirstAsync();
        Assert.Equal(30_000m, last.OldSalary);
        Assert.Equal(33_000m, last.NewSalary);
        Assert.Equal(SalaryChangeSource.Edit, last.Source);
    }
}
