using itoscon.Data;
using itoscon.Models;
using itoscon.Services;
using itoscon.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace itoscon.Tests.Services;

// (C.6) ระบบการลากับ SQL Server จริง: เกินสิทธิ์, วันทับ, คนที่ไม่ใช่หัวหน้าอนุมัติ, กดซ้ำพร้อมกัน, รายงาน
// ใช้ปี 2027 ทั้งหมด (4 ม.ค. 2027 = วันจันทร์) จะได้ไม่ขึ้นกับวันที่รัน test
[Collection(DatabaseCollection.Name)]
public class LeaveServiceTests(SqlServerFixture sql) : IAsyncLifetime
{
    private const int Sick = 1, Personal = 2, Vacation = 3;
    private static readonly DateOnly Mon = new(2027, 1, 4);

    private string _cs = "";
    private readonly FakeTime _time = new(new DateTimeOffset(2027, 1, 6, 3, 0, 0, TimeSpan.Zero)); // พุธ 6 ม.ค. 10:00 น. เวลาไทย

    // ผังทดสอบ: boss → staff, boss → staff2,   other ไม่มีลูกน้อง,   admin เป็น Admin
    //          boss, other, admin ไม่มีหัวหน้า (ใบลาของ boss/other ไปที่ Admin)
    // xUnit สร้าง instance ใหม่ต่อ test → InitializeAsync สร้างฐานข้อมูลใหม่ให้ทุก test
    private Contact _boss = null!, _staff = null!, _staff2 = null!, _other = null!, _admin = null!;
    private Team _team = null!;

    public async Task InitializeAsync()
    {
        _cs = await sql.CreateDatabaseAsync();
        await using var db = SqlServerFixture.CreateContext(_cs);

        var division = new Division { Name = "ฝ่ายทดสอบ" };
        var department = new Department { Name = "แผนกทดสอบ", Division = division };
        _team = new Team { Name = "ทีมทดสอบ", Department = department };
        db.Teams.Add(_team);

        _boss = TestData.Person("Boss");
        _other = TestData.Person("Other");
        _admin = TestData.Person("Admin", admin: true);
        db.Contacts.AddRange(_boss, _other, _admin);
        await db.SaveChangesAsync();

        _staff = TestData.Person("Staff", managerId: _boss.Id);
        _staff.TeamId = _team.Id;
        _staff2 = TestData.Person("Staff2", managerId: _boss.Id);
        db.Contacts.AddRange(_staff, _staff2);
        await db.SaveChangesAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private (AppDbContext Db, LeaveService Service) Create()
    {
        var db = SqlServerFixture.CreateContext(_cs);
        return (db, new LeaveService(db, _time));
    }

    private async Task<LeaveRequest> SubmitOkAsync(Contact who, int type, DateOnly start, DateOnly end)
    {
        var (db, service) = Create();
        await using var _ = db;
        var result = await service.SubmitAsync(who.Id, new LeaveInput(type, start, end, "test"));
        Assert.True(result.Ok, result.Error.ToString());
        return await db.LeaveRequests.AsNoTracking().SingleAsync(r => r.Id == result.Id);
    }

    // ---------- (C.1) ข้อมูลตั้งต้นจาก migration ----------

    [Fact]
    public async Task Migration_SeedsThreeLeaveTypes()
    {
        var (db, service) = Create();
        await using var _ = db;

        var types = await service.GetTypesAsync();

        var expected = new[] { (LeaveTypeCodes.Sick, 30), (LeaveTypeCodes.Personal, 6), (LeaveTypeCodes.Vacation, 10) };
        Assert.Equal(expected, types.Select(t => (t.Code, t.DaysPerYear)));
    }

    // ---------- (C.2) ยื่นใบลา ----------

    [Fact]
    public async Task Submit_CountsWorkingDaysOnly_AndStartsPending()
    {
        // จันทร์ถึงอาทิตย์ = 5 วันทำงาน
        var request = await SubmitOkAsync(_staff, Vacation, Mon, Mon.AddDays(6));

        Assert.Equal(5, request.WorkingDays);
        Assert.Equal(LeaveStatus.Pending, request.Status);
        Assert.Null(request.ApproverId);
    }

    [Fact]
    public async Task Submit_OverBalance_IsRejected()
    {
        // ลากิจมี 6 วัน: ใช้ไป 5 แล้ว ยื่นอีก 2 ต้องไม่ผ่าน
        await SubmitOkAsync(_staff, Personal, Mon, Mon.AddDays(4));
        var (db, service) = Create();
        await using var _ = db;

        var result = await service.SubmitAsync(_staff.Id, new LeaveInput(Personal, Mon.AddDays(7), Mon.AddDays(8), null));

        Assert.Equal(LeaveError.OverBalance, result.Error);
        Assert.Equal(1, await db.LeaveRequests.CountAsync(r => r.ContactId == _staff.Id));
    }

    [Fact]
    public async Task Submit_ExactlyRemainingBalance_IsAllowed()
    {
        await SubmitOkAsync(_staff, Personal, Mon, Mon.AddDays(4));               // 5 วัน
        var last = await SubmitOkAsync(_staff, Personal, Mon.AddDays(7), Mon.AddDays(7)); // วันที่ 6 พอดี

        Assert.Equal(1, last.WorkingDays);
    }

    [Fact]
    public async Task Submit_MoreThanEntitlementInOneRequest_IsRejected()
    {
        var (db, service) = Create();
        await using var _ = db;

        // พักร้อน 10 วัน แต่ยื่น 3 สัปดาห์ (15 วันทำงาน)
        var result = await service.SubmitAsync(_staff.Id, new LeaveInput(Vacation, Mon, Mon.AddDays(18), null));

        Assert.Equal(LeaveError.OverBalance, result.Error);
    }

    [Fact]
    public async Task Submit_RejectedAndCancelledRequests_DoNotUseBalance()
    {
        var first = await SubmitOkAsync(_staff, Personal, Mon, Mon.AddDays(4)); // 5 วัน
        var (db, service) = Create();
        await using (db)
        {
            Assert.True((await service.RejectAsync(_boss.Id, first.Id, first.RowVersion)).Ok);
        }

        // ถูกปฏิเสธแล้ว สิทธิ์ 6 วันกลับมาเต็ม และวันเดิมยื่นใหม่ได้ (ไม่นับว่าทับ)
        var again = await SubmitOkAsync(_staff, Personal, Mon, Mon.AddDays(4));
        Assert.Equal(LeaveStatus.Pending, again.Status);
    }

    [Theory]
    [InlineData(0, 4)]   // ตรงกันทุกวัน
    [InlineData(2, 2)]   // อยู่ข้างในใบเดิม
    [InlineData(-3, 0)]  // ท้ายใบใหม่ชนวันแรกของใบเดิม
    [InlineData(4, 8)]   // หัวใบใหม่ชนวันสุดท้ายของใบเดิม
    [InlineData(-3, 10)] // ครอบใบเดิมทั้งใบ
    public async Task Submit_OverlappingDates_IsRejected(int startOffset, int endOffset)
    {
        await SubmitOkAsync(_staff, Sick, Mon, Mon.AddDays(4)); // จ.–ศ.
        var (db, service) = Create();
        await using var _ = db;

        // ใช้ประเภทอื่นด้วย: วันทับห้ามทุกประเภท ไม่ใช่เฉพาะประเภทเดียวกัน
        var result = await service.SubmitAsync(_staff.Id,
            new LeaveInput(Vacation, Mon.AddDays(startOffset), Mon.AddDays(endOffset), null));

        Assert.Equal(LeaveError.Overlap, result.Error);
    }

    [Fact]
    public async Task Submit_AdjacentDates_AreNotOverlap()
    {
        await SubmitOkAsync(_staff, Sick, Mon, Mon.AddDays(4));             // จ.–ศ.
        await SubmitOkAsync(_staff, Sick, Mon.AddDays(7), Mon.AddDays(7));  // จันทร์ถัดไป
    }

    [Fact]
    public async Task Submit_SameDatesForAnotherPerson_IsAllowed()
    {
        await SubmitOkAsync(_staff, Sick, Mon, Mon.AddDays(4));
        await SubmitOkAsync(_staff2, Sick, Mon, Mon.AddDays(4));
    }

    [Theory]
    [InlineData("2027-01-08", "2027-01-04", LeaveError.InvalidRange)]
    [InlineData("2027-12-31", "2028-01-03", LeaveError.CrossYear)]
    [InlineData("2027-01-09", "2027-01-10", LeaveError.NoWorkingDays)]
    [InlineData("9999-12-31", "9999-12-31", LeaveError.InvalidRange)] // เคยทำให้ AddDays ล้น → 500
    [InlineData("1999-01-04", "1999-01-04", LeaveError.InvalidRange)]
    public async Task Submit_InvalidPeriod_IsRejected(string start, string end, LeaveError expected)
    {
        var (db, service) = Create();
        await using var _ = db;

        var result = await service.SubmitAsync(_staff.Id,
            new LeaveInput(Sick, LeaveService.ParseDate(start)!.Value, LeaveService.ParseDate(end)!.Value, null));

        Assert.Equal(expected, result.Error);
    }

    [Fact]
    public async Task Submit_UnknownType_IsRejected()
    {
        var (db, service) = Create();
        await using var _ = db;

        var result = await service.SubmitAsync(_staff.Id, new LeaveInput(999, Mon, Mon, null));

        Assert.Equal(LeaveError.TypeNotFound, result.Error);
    }

    [Fact]
    public async Task Submit_SameRequestTwiceInParallel_OnlyOneIsSaved()
    {
        // ผู้ใช้กดส่ง 2 แท็บพร้อมกัน: transaction Serializable ต้องกันไม่ให้ได้ใบลาทับกัน 2 ใบ
        var input = new LeaveInput(Vacation, Mon.AddDays(14), Mon.AddDays(15), null);
        var (db1, s1) = Create();
        var (db2, s2) = Create();
        await using var _1 = db1;
        await using var _2 = db2;

        var results = await Task.WhenAll(s1.SubmitAsync(_staff2.Id, input), s2.SubmitAsync(_staff2.Id, input));

        Assert.Single(results, r => r.Ok);
        Assert.Single(results, r => r.Error == LeaveError.Overlap);
        await using var check = SqlServerFixture.CreateContext(_cs);
        Assert.Equal(1, await check.LeaveRequests.CountAsync(r => r.ContactId == _staff2.Id && r.StartDate == input.StartDate));
    }

    // ---------- (C.3) อนุมัติ: เฉพาะหัวหน้าตรง ----------

    [Fact]
    public async Task Approve_ByDirectManager_Succeeds()
    {
        var request = await SubmitOkAsync(_staff, Sick, Mon, Mon);
        var (db, service) = Create();
        await using var _ = db;

        var result = await service.ApproveAsync(_boss.Id, request.Id, request.RowVersion);

        Assert.True(result.Ok);
        var saved = await db.LeaveRequests.AsNoTracking().SingleAsync(r => r.Id == request.Id);
        Assert.Equal(LeaveStatus.Approved, saved.Status);
        Assert.Equal(_boss.Id, saved.ApproverId);
        Assert.Equal(_time.GetUtcNow().UtcDateTime, saved.DecidedAt);
    }

    [Fact]
    public async Task Approve_ByNonManager_IsRejectedAndUnchanged()
    {
        var request = await SubmitOkAsync(_staff, Sick, Mon.AddDays(21), Mon.AddDays(21));
        var (db, service) = Create();
        await using var _ = db;

        var byOther = await service.ApproveAsync(_other.Id, request.Id, request.RowVersion);
        var bySelf = await service.ApproveAsync(_staff.Id, request.Id, request.RowVersion);
        var byColleague = await service.RejectAsync(_staff2.Id, request.Id, request.RowVersion);

        Assert.Equal(LeaveError.NotManager, byOther.Error);
        Assert.Equal(LeaveError.NotManager, bySelf.Error);
        Assert.Equal(LeaveError.NotManager, byColleague.Error);
        var saved = await db.LeaveRequests.AsNoTracking().SingleAsync(r => r.Id == request.Id);
        Assert.Equal(LeaveStatus.Pending, saved.Status);
        Assert.Null(saved.ApproverId);
    }

    [Fact]
    public async Task Inbox_ShowsOnlyPendingRequestsOfDirectReports()
    {
        var mine = await SubmitOkAsync(_staff, Sick, Mon.AddDays(28), Mon.AddDays(28));
        await SubmitOkAsync(_other, Sick, Mon.AddDays(28), Mon.AddDays(28)); // ไม่ใช่ลูกน้องของ boss
        var (db, service) = Create();
        await using var _ = db;

        var bossInbox = await service.GetInboxAsync(_boss.Id);
        var otherInbox = await service.GetInboxAsync(_other.Id);

        Assert.Contains(bossInbox, r => r.Id == mine.Id);
        Assert.All(bossInbox, r => Assert.Equal(LeaveStatus.Pending, r.Status));
        Assert.DoesNotContain(bossInbox, r => r.RequesterName.StartsWith("Other"));
        Assert.Empty(otherInbox);
    }

    // ---------- ผู้ขอไม่มีหัวหน้า → Admin อนุมัติแทน ----------

    [Fact]
    public async Task Approve_RequesterWithoutManager_ByAdmin_Succeeds()
    {
        var request = await SubmitOkAsync(_boss, Sick, Mon, Mon); // boss ไม่มีหัวหน้า
        var (db, service) = Create();
        await using var _ = db;

        var result = await service.ApproveAsync(_admin.Id, request.Id, request.RowVersion);

        Assert.True(result.Ok, result.Error.ToString());
        var saved = await db.LeaveRequests.AsNoTracking().SingleAsync(r => r.Id == request.Id);
        Assert.Equal((LeaveStatus.Approved, (int?)_admin.Id), (saved.Status, saved.ApproverId));
    }

    [Fact]
    public async Task Approve_RequesterWithoutManager_ByNonAdmin_IsRejected()
    {
        var request = await SubmitOkAsync(_boss, Sick, Mon, Mon);
        var (db, service) = Create();
        await using var _ = db;

        // other ไม่ใช่ Admin และไม่ใช่หัวหน้าของ boss
        var result = await service.ApproveAsync(_other.Id, request.Id, request.RowVersion);

        Assert.Equal(LeaveError.NotManager, result.Error);
    }

    [Fact]
    public async Task Approve_RequesterWithManager_ByAdmin_IsRejected()
    {
        // staff มีหัวหน้า (boss) แล้ว → Admin ข้ามหัวหน้าไปอนุมัติแทนไม่ได้
        var request = await SubmitOkAsync(_staff, Sick, Mon, Mon);
        var (db, service) = Create();
        await using var _ = db;

        var result = await service.ApproveAsync(_admin.Id, request.Id, request.RowVersion);

        Assert.Equal(LeaveError.NotManager, result.Error);
        Assert.Equal(LeaveStatus.Pending, (await db.LeaveRequests.AsNoTracking().SingleAsync(r => r.Id == request.Id)).Status);
    }

    [Fact]
    public async Task Approve_AdminOwnRequest_IsRejected()
    {
        var request = await SubmitOkAsync(_admin, Sick, Mon, Mon); // Admin เองก็ไม่มีหัวหน้า
        var (db, service) = Create();
        await using var _ = db;

        var result = await service.ApproveAsync(_admin.Id, request.Id, request.RowVersion);

        Assert.Equal(LeaveError.NotManager, result.Error);
    }

    [Fact]
    public async Task Inbox_Admin_SeesRequestsOfPeopleWithoutManager_ExceptOwn()
    {
        var bossRequest = await SubmitOkAsync(_boss, Sick, Mon, Mon);   // ไม่มีหัวหน้า → Admin เห็น
        var staffRequest = await SubmitOkAsync(_staff, Sick, Mon, Mon); // มีหัวหน้า → Admin ไม่เห็น
        var ownRequest = await SubmitOkAsync(_admin, Sick, Mon, Mon);   // ของตัวเอง → ไม่เห็น
        var (db, service) = Create();
        await using var _ = db;

        var inbox = await service.GetInboxAsync(_admin.Id);
        var count = await service.CountPendingForAsync(_admin.Id);

        var row = Assert.Single(inbox);
        Assert.Equal(bossRequest.Id, row.Id);
        Assert.True(row.RequesterHasNoManager);
        Assert.Equal(1, count);
        Assert.DoesNotContain(inbox, r => r.Id == staffRequest.Id || r.Id == ownRequest.Id);
        Assert.True(await service.CanApproveAsync(_admin.Id));
        Assert.False(await service.CanApproveAsync(_other.Id));
    }

    [Fact]
    public async Task ManagerDeleted_PendingRequestMovesToAdmin()
    {
        var request = await SubmitOkAsync(_staff, Sick, Mon, Mon);

        // หัวหน้าถูกลบ (soft delete) → ลูกน้องไม่มีหัวหน้า (เหมือน ContactsController.DeleteConfirmed)
        await using (var db = SqlServerFixture.CreateContext(_cs))
        {
            await db.Contacts.Where(c => c.ManagerId == _boss.Id)
                .ExecuteUpdateAsync(x => x.SetProperty(c => c.ManagerId, (int?)null));
            await db.Contacts.Where(c => c.Id == _boss.Id)
                .ExecuteUpdateAsync(x => x.SetProperty(c => c.IsDeleted, true));
        }

        var (db2, service) = Create();
        await using var _ = db2;
        Assert.Contains(await service.GetInboxAsync(_admin.Id), r => r.Id == request.Id);
        Assert.True((await service.ApproveAsync(_admin.Id, request.Id, request.RowVersion)).Ok);
    }

    // ---------- (C.4) กันกดซ้ำพร้อมกัน ----------

    [Fact]
    public async Task Approve_WithStaleRowVersion_IsConcurrencyError()
    {
        var request = await SubmitOkAsync(_staff2, Sick, Mon.AddDays(35), Mon.AddDays(35));
        var stale = request.RowVersion;

        // มีการแก้ใบลานี้ (เช่น ระบบ/อีกแท็บ) หลังจากหัวหน้าเปิดหน้าไว้ → RowVersion เปลี่ยน
        await using (var db = SqlServerFixture.CreateContext(_cs))
        {
            var tracked = await db.LeaveRequests.SingleAsync(r => r.Id == request.Id);
            tracked.Reason = "แก้เหตุผล";
            await db.SaveChangesAsync();
        }

        var (db2, service) = Create();
        await using var _ = db2;
        var result = await service.ApproveAsync(_boss.Id, request.Id, stale);

        Assert.Equal(LeaveError.Concurrency, result.Error);
        Assert.Equal(LeaveStatus.Pending, (await db2.LeaveRequests.AsNoTracking().SingleAsync(r => r.Id == request.Id)).Status);
    }

    [Fact]
    public async Task Approve_TwiceInParallel_OnlyOneWins()
    {
        var request = await SubmitOkAsync(_staff2, Sick, Mon.AddDays(42), Mon.AddDays(42));
        var (db1, s1) = Create();
        var (db2, s2) = Create();
        await using var _1 = db1;
        await using var _2 = db2;

        // ทั้งสองถือ RowVersion เดียวกันจากหน้าเว็บ แล้วกดอนุมัติ/ปฏิเสธพร้อมกัน
        var results = await Task.WhenAll(
            s1.ApproveAsync(_boss.Id, request.Id, request.RowVersion),
            s2.RejectAsync(_boss.Id, request.Id, request.RowVersion));

        Assert.Single(results, r => r.Ok);
        Assert.Single(results, r => r.Error is LeaveError.Concurrency or LeaveError.NotPending);
    }

    [Fact]
    public async Task Approve_AlreadyDecided_IsNotPending()
    {
        var request = await SubmitOkAsync(_staff2, Sick, Mon.AddDays(49), Mon.AddDays(49));
        var (db, service) = Create();
        await using var _ = db;
        Assert.True((await service.ApproveAsync(_boss.Id, request.Id, request.RowVersion)).Ok);

        var fresh = await db.LeaveRequests.AsNoTracking().SingleAsync(r => r.Id == request.Id);
        var again = await service.RejectAsync(_boss.Id, request.Id, fresh.RowVersion);

        Assert.Equal(LeaveError.NotPending, again.Error);
    }

    // ---------- ยกเลิก ----------

    [Fact]
    public async Task Cancel_OnlyOwnerAndOnlyPending()
    {
        var request = await SubmitOkAsync(_staff2, Sick, Mon.AddDays(56), Mon.AddDays(56));
        var (db, service) = Create();
        await using var _ = db;

        Assert.Equal(LeaveError.NotOwner, (await service.CancelAsync(_boss.Id, request.Id, request.RowVersion)).Error);
        Assert.True((await service.CancelAsync(_staff2.Id, request.Id, request.RowVersion)).Ok);

        var fresh = await db.LeaveRequests.AsNoTracking().SingleAsync(r => r.Id == request.Id);
        Assert.Equal(LeaveStatus.Cancelled, fresh.Status);
        Assert.Equal(LeaveError.NotPending, (await service.ApproveAsync(_boss.Id, request.Id, fresh.RowVersion)).Error);
    }

    // ---------- ลบพนักงาน ----------

    [Fact]
    public async Task SoftDeleteEmployee_CancelsPendingButKeepsApproved()
    {
        var approved = await SubmitOkAsync(_staff2, Sick, Mon, Mon);
        var pending = await SubmitOkAsync(_staff2, Sick, Mon.AddDays(1), Mon.AddDays(1));
        await using (var db = SqlServerFixture.CreateContext(_cs))
        {
            Assert.True((await new LeaveService(db, _time).ApproveAsync(_boss.Id, approved.Id, approved.RowVersion)).Ok);
        }

        await using (var db = SqlServerFixture.CreateContext(_cs))
        {
            Assert.NotNull(await new ContactService(db).SoftDeleteAsync(_staff2.Id));
        }

        await using var check = SqlServerFixture.CreateContext(_cs);
        var statuses = await check.LeaveRequests.IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.ContactId == _staff2.Id)
            .ToDictionaryAsync(r => r.Id, r => r.Status);
        Assert.Equal(LeaveStatus.Approved, statuses[approved.Id]);
        Assert.Equal(LeaveStatus.Cancelled, statuses[pending.Id]);
        Assert.Empty(await new LeaveService(check, _time).GetInboxAsync(_boss.Id));
    }

    // ---------- (C.5) รายงาน ----------

    [Fact]
    public async Task Balances_SplitApprovedAndPending()
    {
        // ใช้ปีแยก (2029) ไม่ปนกับ test อื่นใน class เดียวกัน
        var monday2029 = new DateOnly(2029, 1, 1); // 1 ม.ค. 2029 = จันทร์
        var approved = await SubmitOkAsync(_staff, Vacation, monday2029, monday2029.AddDays(1));          // 2 วัน
        await SubmitOkAsync(_staff, Vacation, monday2029.AddDays(7), monday2029.AddDays(9));                // 3 วัน รอ
        var (db, service) = Create();
        await using var _ = db;
        Assert.True((await service.ApproveAsync(_boss.Id, approved.Id, approved.RowVersion)).Ok);

        var balances = await service.GetBalancesAsync(_staff.Id, 2029);

        var vacation = Assert.Single(balances, b => b.LeaveTypeId == Vacation);
        Assert.Equal((10, 2, 3, 5), (vacation.Entitled, vacation.Approved, vacation.Pending, vacation.Remaining));
        Assert.Equal(30, Assert.Single(balances, b => b.LeaveTypeId == Sick).Remaining);
    }

    [Fact]
    public async Task Reports_GroupByDepartmentAndMonth_AndWhoIsOnLeaveToday()
    {
        var year = 2030;
        var feb = new DateOnly(year, 2, 4);  // จันทร์
        var request = await SubmitOkAsync(_staff, Sick, feb, feb.AddDays(2)); // 3 วัน, staff อยู่ในแผนกทดสอบ
        var pending = await SubmitOkAsync(_staff2, Sick, feb, feb);         // ยังไม่อนุมัติ → ไม่นับ
        var (db, service) = Create();
        await using var _ = db;
        Assert.True((await service.ApproveAsync(_boss.Id, request.Id, request.RowVersion)).Ok);

        var monthly = await service.GetDepartmentMonthlyAsync(year);
        var onLeave = await service.GetOnLeaveAsync(feb.AddDays(1), _admin.Id, LeaveViewScope.Everyone);
        var counts = await service.CountOnLeaveByDepartmentAsync(feb.AddDays(1), _admin.Id, LeaveViewScope.Everyone);
        var nobody = await service.GetOnLeaveAsync(feb.AddDays(3), _admin.Id, LeaveViewScope.Everyone);

        var row = Assert.Single(monthly);
        Assert.Equal(("แผนกทดสอบ", 2, 1, 3), (row.Department, row.Month, row.Requests, row.Days));
        Assert.Equal(_staff.FirstName + " " + _staff.LastName, Assert.Single(onLeave).Name);
        Assert.Equal(("แผนกทดสอบ", 1), (Assert.Single(counts).Department, counts[0].People));
        Assert.Empty(nobody);
        Assert.Equal(LeaveStatus.Pending, (await db.LeaveRequests.AsNoTracking().SingleAsync(r => r.Id == pending.Id)).Status);
    }

    [Fact]
    public async Task OnLeaveToday_IsScopedByRole()
    {
        // staff (ลูกน้อง boss) และ other (ไม่เกี่ยวกับ boss) ลาวันเดียวกัน
        var day = Mon.AddDays(14);
        var staffLeave = await SubmitOkAsync(_staff, Sick, day, day);
        var otherLeave = await SubmitOkAsync(_other, Sick, day, day);
        var (db, service) = Create();
        await using var _ = db;
        Assert.True((await service.ApproveAsync(_boss.Id, staffLeave.Id, staffLeave.RowVersion)).Ok);
        Assert.True((await service.ApproveAsync(_admin.Id, otherLeave.Id, otherLeave.RowVersion)).Ok); // other ไม่มีหัวหน้า

        async Task<List<string>> NamesFor(Contact viewer)
        {
            var scope = await service.GetViewScopeAsync(viewer.Id);
            return (await service.GetOnLeaveAsync(day, viewer.Id, scope)).Select(r => r.Name).ToList();
        }
        string Name(Contact c) => c.FirstName + " " + c.LastName;

        Assert.Equal(LeaveViewScope.Everyone, await service.GetViewScopeAsync(_admin.Id));
        Assert.Equal(LeaveViewScope.Team, await service.GetViewScopeAsync(_boss.Id));
        Assert.Equal(LeaveViewScope.Self, await service.GetViewScopeAsync(_staff2.Id));

        Assert.Equal(new[] { Name(_other), Name(_staff) }.OrderBy(n => n), (await NamesFor(_admin)).OrderBy(n => n)); // Admin: ทุกคน
        Assert.Equal(new[] { Name(_staff) }, await NamesFor(_boss));    // หัวหน้า: เฉพาะลูกน้อง (และตัวเอง)
        Assert.Equal(new[] { Name(_staff) }, await NamesFor(_staff));   // พนักงาน: ของตัวเอง
        Assert.Empty(await NamesFor(_staff2));                          // เพื่อนร่วมทีมไม่เห็นกัน
        Assert.Equal(new[] { Name(_other) }, await NamesFor(_other));

        var bossCounts = await service.CountOnLeaveByDepartmentAsync(day, _boss.Id, LeaveViewScope.Team);
        Assert.Equal(1, bossCounts.Sum(c => c.People)); // ตัวเลขต่อแผนกก็นับเฉพาะคนที่เห็นได้
    }

    // ---------- ลาย้อนหลัง ----------

    [Fact]
    public async Task Submit_Backdated30Days_IsAllowed_31Days_IsRejected()
    {
        // วันนี้ (FakeTime) = พุธ 6 ม.ค. 2027 → ย้อนได้ถึง 7 ธ.ค. 2026 (จันทร์)
        var earliest = new DateOnly(2026, 12, 7);
        var (db, service) = Create();
        await using var _ = db;

        Assert.Equal(earliest, service.EarliestStartDate());
        var tooFar = await service.SubmitAsync(_staff.Id, new LeaveInput(Sick, earliest.AddDays(-3), earliest.AddDays(-3), null)); // ศุกร์ 4 ธ.ค.
        var ok = await service.SubmitAsync(_staff.Id, new LeaveInput(Sick, earliest, earliest, null));

        Assert.Equal(LeaveError.BackdateTooFar, tooFar.Error);
        Assert.True(ok.Ok, ok.Error.ToString());
    }

    [Fact]
    public void Today_UsesBangkokTime()
    {
        // 18:00 UTC วันที่ 6 = ตี 1 ของวันที่ 7 เวลาไทย
        var service = new LeaveService(null!, new FakeTime(new DateTimeOffset(2027, 1, 6, 18, 0, 0, TimeSpan.Zero)));
        Assert.Equal(new DateOnly(2027, 1, 7), service.Today());
    }
}
