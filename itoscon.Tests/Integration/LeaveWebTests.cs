using System.Net;
using itoscon.Models;
using itoscon.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace itoscon.Tests.Integration;

// (C.6) ระบบการลาผ่าน HTTP ทั้งระบบ (cookie, antiforgery, routing, controller, service, SQL Server)
// กรณีบังคับของโจทย์: ลาเกินสิทธิ์, วันทับกัน, คนที่ไม่ใช่หัวหน้าพยายามอนุมัติ
// ฐานข้อมูลใช้ร่วมกับ WebTests → ทุก test สร้างผู้ใช้ใหม่ของตัวเอง ข้อมูลจึงไม่ชนกัน
[Collection(WebCollection.Name)]
public class LeaveWebTests(WebAppFixture app)
{
    // วันจันทร์แรกของปีหน้า: อยู่ในอนาคตเสมอ (ไม่ติดกฎลาย้อนหลัง 30 วัน ไม่ว่าจะรัน test วันไหน)
    // และ test ใช้ไม่เกิน +21 วัน จึงไม่ข้ามปี
    private static readonly DateOnly Mon = FirstMondayOfNextYear();

    private static DateOnly FirstMondayOfNextYear()
    {
        var d = new DateOnly(DateTime.UtcNow.Year + 1, 1, 1);
        while (d.DayOfWeek != DayOfWeek.Monday) d = d.AddDays(1);
        return d;
    }

    private static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private async Task<Contact> AddAsync(Contact contact)
    {
        await using var db = app.CreateDb();
        db.Contacts.Add(contact);
        await db.SaveChangesAsync();
        return contact;
    }

    private async Task<HttpClient> LoginAsync(Contact user)
    {
        var client = app.CreateClient();
        Assert.Equal(HttpStatusCode.Redirect, (await client.LoginAsync(user.Email, TestData.Password)).StatusCode);
        return client;
    }

    // หัวหน้า 1 คน + ลูกน้อง 1 คน + คนนอกสายงาน 1 คน
    private async Task<(Contact Boss, Contact Staff, Contact Outsider)> TeamAsync()
    {
        var boss = await AddAsync(TestData.Person("LeaveBoss"));
        var staff = await AddAsync(TestData.Person("LeaveStaff", managerId: boss.Id));
        var outsider = await AddAsync(TestData.Person("LeaveOutsider"));
        return (boss, staff, outsider);
    }

    private static Task<HttpResponseMessage> SubmitAsync(HttpClient client, int typeId, DateOnly start, DateOnly end) =>
        client.PostFormAsync("/Leave/Create", "/Leave/Create", new Dictionary<string, string>
        {
            ["LeaveTypeId"] = typeId.ToString(),
            ["StartDate"] = Iso(start),
            ["EndDate"] = Iso(end),
            ["Reason"] = "ทดสอบ"
        });

    private async Task<LeaveRequest> SingleRequestAsync(Contact who)
    {
        await using var db = app.CreateDb();
        return await db.LeaveRequests.AsNoTracking().SingleAsync(r => r.ContactId == who.Id);
    }

    [Theory]
    [InlineData("/Leave")]
    [InlineData("/Leave/Create")]
    [InlineData("/Leave/Approvals")]
    [InlineData("/Leave/Report")]
    public async Task Pages_RenderForLoggedInUser(string url)
    {
        var (_, staff, _) = await TeamAsync();
        var client = await LoginAsync(staff);

        var response = await client.GetAsync(url);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Pages_RequireLogin()
    {
        var response = await app.CreateClient().GetAsync("/Leave");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Authent/Login", response.Headers.Location!.PathAndQuery);
    }

    [Fact]
    public async Task Submit_Valid_RedirectsAndSavesPending()
    {
        var (_, staff, _) = await TeamAsync();
        var client = await LoginAsync(staff);

        var response = await SubmitAsync(client, typeId: 3, Mon, Mon.AddDays(4));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var saved = await SingleRequestAsync(staff);
        Assert.Equal((LeaveStatus.Pending, 5), (saved.Status, saved.WorkingDays));
    }

    [Fact]
    public async Task Submit_OverBalance_ShowsFormAndSavesNothing()
    {
        var (_, staff, _) = await TeamAsync();
        var client = await LoginAsync(staff);

        // ลากิจมีสิทธิ์ 6 วัน แต่ขอ 2 สัปดาห์ (10 วันทำงาน)
        var response = await SubmitAsync(client, typeId: 2, Mon, Mon.AddDays(11));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode); // แสดงฟอร์มเดิมพร้อมข้อความ ไม่ redirect
        await using var db = app.CreateDb();
        Assert.False(await db.LeaveRequests.AnyAsync(r => r.ContactId == staff.Id));
    }

    [Fact]
    public async Task Submit_OverlappingDates_ShowsFormAndKeepsOneRequest()
    {
        var (_, staff, _) = await TeamAsync();
        var client = await LoginAsync(staff);
        Assert.Equal(HttpStatusCode.Redirect, (await SubmitAsync(client, 1, Mon, Mon.AddDays(2))).StatusCode);

        var response = await SubmitAsync(client, 3, Mon.AddDays(2), Mon.AddDays(4));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using var db = app.CreateDb();
        Assert.Equal(1, await db.LeaveRequests.CountAsync(r => r.ContactId == staff.Id));
    }

    [Fact]
    public async Task Submit_ExtremeDate_ShowsErrorInsteadOfCrashing()
    {
        var (_, staff, _) = await TeamAsync();
        var client = await LoginAsync(staff);

        var response = await SubmitAsync(client, 1, new DateOnly(9999, 12, 31), new DateOnly(9999, 12, 31));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode); // ฟอร์มพร้อมข้อความ ไม่ใช่ 500
        await using var db = app.CreateDb();
        Assert.False(await db.LeaveRequests.AnyAsync(r => r.ContactId == staff.Id));
    }

    [Fact]
    public async Task Submit_WithoutAntiforgeryToken_IsRejected()
    {
        var (_, staff, _) = await TeamAsync();
        var client = await LoginAsync(staff);

        var response = await client.PostAsync("/Leave/Create", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["LeaveTypeId"] = "1",
            ["StartDate"] = Iso(Mon),
            ["EndDate"] = Iso(Mon)
        }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Submit_CannotOverPostStatusOrRequester()
    {
        var (boss, staff, _) = await TeamAsync();
        var client = await LoginAsync(staff);

        // พยายามส่งช่องที่ไม่มีในฟอร์ม: อนุมัติตัวเอง / ยื่นในนามคนอื่น
        await client.PostFormAsync("/Leave/Create", "/Leave/Create", new Dictionary<string, string>
        {
            ["LeaveTypeId"] = "1",
            ["StartDate"] = Iso(Mon),
            ["EndDate"] = Iso(Mon),
            ["Status"] = "1",
            ["ApproverId"] = boss.Id.ToString(),
            ["ContactId"] = boss.Id.ToString()
        });

        var saved = await SingleRequestAsync(staff);
        Assert.Equal(LeaveStatus.Pending, saved.Status);
        Assert.Null(saved.ApproverId);
    }

    [Fact]
    public async Task Approve_ByNonManager_IsForbiddenAndUnchanged()
    {
        var (_, staff, outsider) = await TeamAsync();
        var staffClient = await LoginAsync(staff);
        await SubmitAsync(staffClient, 1, Mon, Mon);
        var request = await SingleRequestAsync(staff);

        // คนนอกสายงานยิง POST ตรง (มี token ของตัวเอง และ RowVersion ถูกต้อง)
        var outsiderClient = await LoginAsync(outsider);
        var response = await outsiderClient.PostFormAsync("/Leave/Create", $"/Leave/Approve/{request.Id}",
            new Dictionary<string, string> { ["rowVersion"] = Convert.ToBase64String(request.RowVersion) });

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Authent/AccessDenied", response.Headers.Location!.PathAndQuery);
        Assert.Equal(LeaveStatus.Pending, (await SingleRequestAsync(staff)).Status);

        // ผู้ขอก็อนุมัติใบลาของตัวเองไม่ได้
        var self = await staffClient.PostFormAsync("/Leave/Create", $"/Leave/Approve/{request.Id}",
            new Dictionary<string, string> { ["rowVersion"] = Convert.ToBase64String(request.RowVersion) });
        Assert.StartsWith("/Authent/AccessDenied", self.Headers.Location!.PathAndQuery);
        Assert.Equal(LeaveStatus.Pending, (await SingleRequestAsync(staff)).Status);
    }

    [Fact]
    public async Task Approve_ByDirectManager_ApprovesAndShowsInInbox()
    {
        var (boss, staff, _) = await TeamAsync();
        var staffClient = await LoginAsync(staff);
        await SubmitAsync(staffClient, 1, Mon.AddDays(7), Mon.AddDays(7));
        var request = await SingleRequestAsync(staff);

        var bossClient = await LoginAsync(boss);
        var inbox = await bossClient.GetStringAsync("/Leave/Approvals");
        Assert.Contains(staff.LastName, inbox);

        var response = await bossClient.PostFormAsync("/Leave/Approvals", $"/Leave/Approve/{request.Id}",
            new Dictionary<string, string> { ["rowVersion"] = Convert.ToBase64String(request.RowVersion) });

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Leave/Approvals", response.Headers.Location!.OriginalString);
        var saved = await SingleRequestAsync(staff);
        Assert.Equal((LeaveStatus.Approved, (int?)boss.Id), (saved.Status, saved.ApproverId));
    }

    [Fact]
    public async Task Approve_RequesterWithoutManager_ByAdmin_ApprovesViaHttp()
    {
        var (_, _, outsider) = await TeamAsync(); // outsider ไม่มีหัวหน้า
        var outsiderClient = await LoginAsync(outsider);
        await SubmitAsync(outsiderClient, 1, Mon.AddDays(21), Mon.AddDays(21));
        var request = await SingleRequestAsync(outsider);

        var adminClient = app.CreateClient();
        Assert.Equal(HttpStatusCode.Redirect,
            (await adminClient.LoginAsync(WebAppFixture.AdminEmail, WebAppFixture.AdminPassword)).StatusCode);
        Assert.Contains(outsider.LastName, await adminClient.GetStringAsync("/Leave/Approvals"));

        var response = await adminClient.PostFormAsync("/Leave/Approvals", $"/Leave/Approve/{request.Id}",
            new Dictionary<string, string> { ["rowVersion"] = Convert.ToBase64String(request.RowVersion) });

        Assert.StartsWith("/Leave/Approvals", response.Headers.Location!.OriginalString);
        Assert.Equal(LeaveStatus.Approved, (await SingleRequestAsync(outsider)).Status);
    }

    [Fact]
    public async Task Report_OnLeaveToday_IsScopedByRole()
    {
        var (boss, staff, outsider) = await TeamAsync();
        // ใส่ใบลาที่อนุมัติแล้วครอบวันนี้ลง DB ตรง ๆ (±1 วัน กันเรื่องเขตเวลาของเครื่องที่รัน test)
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        await using (var db = app.CreateDb())
        {
            db.LeaveRequests.Add(new LeaveRequest
            {
                ContactId = staff.Id, LeaveTypeId = 1, StartDate = today.AddDays(-1), EndDate = today.AddDays(1),
                WorkingDays = 1, Reason = "", Status = LeaveStatus.Approved, ApproverId = boss.Id
            });
            await db.SaveChangesAsync();
        }
        var staffName = $"{staff.FirstName} {staff.LastName}<";   // ปิดท้ายด้วย < (จบ cell) กันชื่อที่ขึ้นต้นเหมือนกัน

        var asBoss = await (await LoginAsync(boss)).GetStringAsync("/Leave/Report");
        var asStaff = await (await LoginAsync(staff)).GetStringAsync("/Leave/Report");
        var asOutsider = await (await LoginAsync(outsider)).GetStringAsync("/Leave/Report");
        var adminClient = app.CreateClient();
        await adminClient.LoginAsync(WebAppFixture.AdminEmail, WebAppFixture.AdminPassword);
        var asAdmin = await adminClient.GetStringAsync("/Leave/Report");

        Assert.Contains(staffName, asBoss);       // หัวหน้าเห็นลูกน้อง
        Assert.Contains(staffName, asStaff);      // เห็นของตัวเอง
        Assert.Contains(staffName, asAdmin);      // Admin เห็นทุกคน
        Assert.DoesNotContain(staffName, asOutsider); // คนนอกสายงานไม่เห็น
    }

    [Fact]
    public async Task Submit_BackdatedMoreThan30Days_ShowsError()
    {
        var (_, staff, _) = await TeamAsync();
        var client = await LoginAsync(staff);
        var longAgo = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-45);

        var response = await SubmitAsync(client, 1, longAgo, longAgo);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using var db = app.CreateDb();
        Assert.False(await db.LeaveRequests.AnyAsync(r => r.ContactId == staff.Id));
    }

    [Fact]
    public async Task Approve_Twice_SecondClickDoesNotChangeDecision()
    {
        var (boss, staff, _) = await TeamAsync();
        var staffClient = await LoginAsync(staff);
        await SubmitAsync(staffClient, 1, Mon.AddDays(14), Mon.AddDays(14));
        var request = await SingleRequestAsync(staff);
        var bossClient = await LoginAsync(boss);
        var fields = new Dictionary<string, string> { ["rowVersion"] = Convert.ToBase64String(request.RowVersion) };

        await bossClient.PostFormAsync("/Leave/Approvals", $"/Leave/Approve/{request.Id}", new(fields));
        // แท็บเก่ายังถือ RowVersion เดิม แล้วกด "ไม่อนุมัติ"
        await bossClient.PostFormAsync("/Leave/Create", $"/Leave/Reject/{request.Id}", new(fields));

        Assert.Equal(LeaveStatus.Approved, (await SingleRequestAsync(staff)).Status);
    }
}
