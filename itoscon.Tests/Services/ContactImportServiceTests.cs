using System.Text;
using itoscon.Models;
using itoscon.Services;
using itoscon.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace itoscon.Tests.Services;

// (4.8) นำเข้า CSV: ตรวจทุกแถว, บอกแถวที่ผิด, บันทึกทั้งหมดหรือไม่บันทึกเลย
[Collection(DatabaseCollection.Name)]
public class ContactImportServiceTests(SqlServerFixture sql) : IAsyncLifetime
{
    private string _cs = "";
    private Contact _existing = null!;

    private const string Header = "FirstName,LastName,Phone,Email,Password,Team,Role,SubRole,ManagerEmail,Salary";

    public async Task InitializeAsync()
    {
        _cs = await sql.CreateDatabaseAsync();
        await using var db = SqlServerFixture.CreateContext(_cs);

        var division = new Division { Name = "IT" };
        var dev = new Department { Name = "Dev", Division = division };
        var ops = new Department { Name = "Ops", Division = division };
        db.Teams.AddRange(
            new Team { Name = "Web", Department = dev },
            new Team { Name = "Core", Department = dev },
            new Team { Name = "Core", Department = ops }); // ชื่อทีมซ้ำคนละแผนก
        db.Roles.Add(new Role { Name = "Developer" });

        _existing = TestData.Person("Existing");
        db.Contacts.Add(_existing);
        await db.SaveChangesAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<ImportResult> ImportAsync(params string[] lines)
    {
        var bytes = Csv.Utf8WithBom.GetPreamble().Concat(Encoding.UTF8.GetBytes(string.Join("\r\n", lines))).ToArray();
        await using var db = SqlServerFixture.CreateContext(_cs);
        return await new ContactImportService(db, new KeyText()).ImportAsync(bytes);
    }

    private async Task<int> CountAsync()
    {
        await using var db = SqlServerFixture.CreateContext(_cs);
        return await db.Contacts.CountAsync();
    }

    [Fact]
    public async Task ValidFile_ImportsAll_WithManagersInsideFileAndInDb()
    {
        var result = await ImportAsync(
            Header,
            $"Anan,Lead,0811111111,anan@import.test,Secret1,Web,Developer,,{_existing.Email},50000",
            "Busaba,Dev,812222222,busaba@import.test,Secret1,Dev / Core,,,anan@import.test,\"30,000\"",
            "Chai,Ops,0813333333,chai@import.test,Secret1,IT / Ops / Core,,,,");

        Assert.True(result.Success);
        Assert.Equal(3, result.Imported);

        await using var db = SqlServerFixture.CreateContext(_cs);
        var anan = await db.Contacts.SingleAsync(c => c.Email == "anan@import.test");
        var busaba = await db.Contacts.Include(c => c.Team).SingleAsync(c => c.Email == "busaba@import.test");
        Assert.Equal(_existing.Id, anan.ManagerId);
        Assert.Equal(anan.Id, busaba.ManagerId);           // หัวหน้าอยู่ในไฟล์เดียวกัน
        Assert.Equal("0812222222", busaba.Phone);          // เติม 0 ที่ Excel ตัดทิ้ง
        Assert.Equal(30_000m, busaba.Salary);
        Assert.Equal("Core", busaba.Team!.Name);
        Assert.True(await db.SalaryHistories.AnyAsync(h => h.ContactId == anan.Id && h.Source == SalaryChangeSource.Create));
    }

    [Fact]
    public async Task AnyInvalidRow_SavesNothing_AndReportsEveryProblemWithRowNumber()
    {
        var before = await CountAsync();

        var result = await ImportAsync(
            Header,
            "Good,Row,0811111111,good@import.test,Secret1,,,,,",          // แถว 2 ถูก
            ",NoFirst,0812222222,nofirst@import.test,Secret1,,,,,",        // แถว 3 ไม่มีชื่อ
            $"Dup,Db,0813333333,{_existing.Email},Secret1,,,,,",            // แถว 4 อีเมลซ้ำในระบบ
            "Dup,File,0814444444,good@import.test,Secret1,,,,,",            // แถว 5 อีเมลซ้ำกับแถว 2
            "Bad,Team,0815555555,team@import.test,Secret1,Core,,,,",        // แถว 6 ทีมกำกวม
            "Bad,Salary,0816666666,salary@import.test,Secret1,,,,,abc",     // แถว 7 เงินเดือนไม่ใช่ตัวเลข
            "Bad,Phone,12345,phone@import.test,123,Nope,Ghost,,missing@x.test,"); // แถว 8 หลายจุด

        Assert.False(result.Success);
        Assert.Equal(before, await CountAsync()); // ไม่มีแถวไหนถูกบันทึก แม้แถว 2 จะถูก

        void Has(int row, string column) =>
            Assert.Contains(result.Errors, e => e.Row == row && e.Column == column);

        Has(3, "FirstName");
        Has(4, "Email");
        Has(5, "Email");
        Has(6, "Team");
        Has(7, "Salary");
        Has(8, "Phone");
        Has(8, "Password");
        Has(8, "Team");
        Has(8, "Role");
        Has(8, "ManagerEmail");
        Assert.DoesNotContain(result.Errors, e => e.Row == 2);
    }

    [Fact]
    public async Task ManagersPointingAtEachOtherInFile_IsRejected()
    {
        var result = await ImportAsync(
            Header,
            "A,Loop,0811111111,a@loop.test,Secret1,,,,b@loop.test,",
            "B,Loop,0812222222,b@loop.test,Secret1,,,,a@loop.test,");

        Assert.False(result.Success);
        Assert.Contains(result.Errors, e => e.Row == 2 && e.MessageKeyIs("err.managerLoop"));
        Assert.Contains(result.Errors, e => e.Row == 3 && e.MessageKeyIs("err.managerLoop"));
    }

    [Fact]
    public async Task ThaiHeaders_AreAccepted()
    {
        var result = await ImportAsync(
            "ชื่อ,นามสกุล,เบอร์โทร,อีเมล,รหัสผ่าน",
            "สมหญิง,รักดี,0817777777,somying@import.test,Secret1");

        Assert.True(result.Success);
    }

    [Fact]
    public async Task MissingRequiredColumn_IsFileLevelError()
    {
        var result = await ImportAsync("FirstName,LastName,Email", "A,B,a@b.test");

        var error = Assert.Single(result.Errors);
        Assert.Equal(0, error.Row);
    }

    [Fact]
    public async Task NonUtf8File_IsRejected()
    {
        await using var db = SqlServerFixture.CreateContext(_cs);
        var windows874Bytes = new byte[] { 0xA1, 0xA2, (byte)',', (byte)'x', (byte)'\n', 0xA3, (byte)',', (byte)'y' };

        var result = await new ContactImportService(db, new KeyText()).ImportAsync(windows874Bytes);

        Assert.True(result.Errors.Single().MessageKeyIs("import.err.notUtf8"));
    }
}

internal static class ImportErrorAssertions
{
    // KeyText คืน key ตรง ๆ จึงเทียบ key ได้ (ยกเว้นข้อความจาก DataAnnotations ที่ขึ้นกับ Loc.Current)
    public static bool MessageKeyIs(this ImportError error, string key) => error.Message == key;
}
