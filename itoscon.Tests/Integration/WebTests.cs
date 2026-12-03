using System.Net;
using System.Net.Http.Json;
using itoscon.Models.Api;
using itoscon.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace itoscon.Tests.Integration;

// (4.5) ทดสอบผ่าน HTTP ทั้งระบบ: login, เพิ่ม/ลบพนักงาน, ลบหัวหน้าแล้วลูกน้องต้องไม่มีหัวหน้า
// รวมถึงสิทธิ์ (4.1/4.2), ล็อกบัญชี (4.3), CSV (4.7), API (4.9), health (4.10)
[Collection(WebCollection.Name)]
public class WebTests(WebAppFixture app)
{
    private async Task<HttpClient> AdminAsync()
    {
        var client = app.CreateClient();
        var response = await client.LoginAsync(WebAppFixture.AdminEmail, WebAppFixture.AdminPassword);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return client;
    }

    // สร้างผู้ใช้ทั่วไปใน DB โดยตรง แล้ว login ด้วย HTTP
    private async Task<(HttpClient Client, itoscon.Models.Contact User)> UserAsync(decimal? salary = null, int? managerId = null)
    {
        var user = TestData.Person("User", salary, managerId: managerId);
        await using (var db = app.CreateDb())
        {
            db.Contacts.Add(user);
            await db.SaveChangesAsync();
        }
        var client = app.CreateClient();
        Assert.Equal(HttpStatusCode.Redirect, (await client.LoginAsync(user.Email, TestData.Password)).StatusCode);
        return (client, user);
    }

    private async Task<itoscon.Models.Contact> AddAsync(itoscon.Models.Contact contact)
    {
        await using var db = app.CreateDb();
        db.Contacts.Add(contact);
        await db.SaveChangesAsync();
        return contact;
    }

    // ---------- login ----------

    [Fact]
    public async Task Login_ValidCredentials_RedirectsToContacts()
    {
        var client = app.CreateClient();
        var response = await client.LoginAsync(WebAppFixture.AdminEmail, WebAppFixture.AdminPassword);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Contacts", response.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Contacts")).StatusCode);
    }

    [Fact]
    public async Task Login_WrongPassword_StaysOnLoginPage()
    {
        var client = app.CreateClient();
        var response = await client.LoginAsync(WebAppFixture.AdminEmail, "wrong-password");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode); // แสดงฟอร์มพร้อมข้อความผิดพลาด ไม่ redirect
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/Contacts")).StatusCode); // ยังไม่ได้ login
    }

    [Fact]
    public async Task Login_FiveWrongPasswords_LocksAccount()
    {
        var user = await AddAsync(TestData.Person("Locked"));
        var client = app.CreateClient();

        for (var i = 0; i < 5; i++) await client.LoginAsync(user.Email, "wrong");
        var withCorrectPassword = await client.LoginAsync(user.Email, TestData.Password);

        Assert.Equal(HttpStatusCode.OK, withCorrectPassword.StatusCode); // ยังอยู่หน้า Login
        await using var db = app.CreateDb();
        Assert.NotNull((await db.Contacts.SingleAsync(c => c.Id == user.Id)).LockoutEnd);
    }

    [Fact]
    public async Task Pages_RequireLogin()
    {
        var response = await app.CreateClient().GetAsync("/Contacts");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Authent/Login", response.Headers.Location!.PathAndQuery);
    }

    // ---------- เพิ่ม / ลบ ----------

    [Fact]
    public async Task CreateContact_ThroughForm_IsSaved()
    {
        var client = await AdminAsync();
        var email = $"created-{Guid.NewGuid():N}@itoscon.test";

        var response = await client.PostFormAsync("/Contacts/Create", "/Contacts/Create", new()
        {
            ["FirstName"] = "สร้าง",
            ["LastName"] = "ผ่านฟอร์ม",
            ["Phone"] = "0891234567",
            ["Email"] = email,
            ["Password"] = "Secret1",
            ["Salary"] = "25000"
        });

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        await using var db = app.CreateDb();
        var saved = await db.Contacts.SingleAsync(c => c.Email == email);
        Assert.Equal("สร้าง", saved.FirstName);
        Assert.Equal(25_000m, saved.Salary);
        Assert.NotEqual("Secret1", saved.Password); // เก็บเป็น hash
    }

    [Fact]
    public async Task CreateContact_WithoutAntiforgeryToken_IsRejected()
    {
        var client = await AdminAsync();

        var response = await client.PostAsync("/Contacts/Create", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["FirstName"] = "x", ["LastName"] = "x", ["Phone"] = "0891234567", ["Email"] = "csrf@itoscon.test", ["Password"] = "Secret1"
        }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task DeleteContact_IsSoftDeleted()
    {
        var client = await AdminAsync();
        var victim = await AddAsync(TestData.Person("Victim"));

        var response = await client.PostFormAsync($"/Contacts/Delete/{victim.Id}", $"/Contacts/Delete/{victim.Id}", new());

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        await using var db = app.CreateDb();
        Assert.False(await db.Contacts.AnyAsync(c => c.Id == victim.Id));
        Assert.True(await db.Contacts.IgnoreQueryFilters().AnyAsync(c => c.Id == victim.Id && c.IsDeleted));
    }

    [Fact]
    public async Task DeleteManager_SubordinatesHaveNoManager()
    {
        var client = await AdminAsync();
        var manager = await AddAsync(TestData.Person("Manager"));
        var sub1 = await AddAsync(TestData.Person("Sub", managerId: manager.Id));
        var sub2 = await AddAsync(TestData.Person("Sub", managerId: manager.Id));

        await client.PostFormAsync($"/Contacts/Delete/{manager.Id}", $"/Contacts/Delete/{manager.Id}", new());

        await using var db = app.CreateDb();
        var subs = await db.Contacts.Where(c => c.Id == sub1.Id || c.Id == sub2.Id).ToListAsync();
        Assert.Equal(2, subs.Count);
        Assert.All(subs, s => Assert.Null(s.ManagerId));
    }

    // ---------- (4.1) สิทธิ์ ----------

    [Theory]
    [InlineData("/Organization")]
    [InlineData("/Roles")]
    [InlineData("/Bulk")]
    [InlineData("/Contacts/Deleted")]
    [InlineData("/Contacts/Import")]
    [InlineData("/Reports/Salary")]
    public async Task NonAdmin_CannotOpenAdminPages(string url)
    {
        var (client, _) = await UserAsync();

        var response = await client.GetAsync(url);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Authent/AccessDenied", response.Headers.Location!.PathAndQuery);
    }

    [Fact]
    public async Task NonAdmin_CannotDelete_EvenWithValidToken()
    {
        var (client, _) = await UserAsync();
        var target = await AddAsync(TestData.Person("Target"));
        var token = await client.GetTokenAsync("/Contacts/Create"); // token ของผู้ใช้คนนี้เอง

        var response = await client.PostAsync($"/Contacts/Delete/{target.Id}",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Authent/AccessDenied", response.Headers.Location!.PathAndQuery);
        await using var db = app.CreateDb();
        Assert.True(await db.Contacts.AnyAsync(c => c.Id == target.Id)); // ยังไม่ถูกลบ
    }

    [Fact]
    public async Task Admin_CanOpenOrganization()
    {
        var client = await AdminAsync();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Organization")).StatusCode);
    }

    // ---------- (4.9) API + (4.2) เงินเดือน ----------

    [Fact]
    public async Task Api_WithoutLogin_Returns401()
    {
        var response = await app.CreateClient().GetAsync("/api/contacts");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Api_ReturnsPagedDtos_AndHidesSalaryOutsideScope()
    {
        var stranger = await AddAsync(TestData.Person("Stranger", 77_777m));
        var (client, me) = await UserAsync(salary: 40_000m);

        var page = await client.GetFromJsonAsync<PagedResult<ContactDto>>("/api/contacts?pageSize=100&search=" + stranger.Email);
        var mine = await client.GetFromJsonAsync<ContactDto>($"/api/contacts/{me.Id}");

        var dto = Assert.Single(page!.Items);
        Assert.Equal(stranger.Id, dto.Id);
        Assert.Null(dto.Salary);
        Assert.False(dto.SalaryVisible);
        Assert.Equal(40_000m, mine!.Salary);
    }

    [Fact]
    public async Task Api_InvalidPageSize_Returns400()
    {
        var client = await AdminAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/contacts?pageSize=1000")).StatusCode);
    }

    [Fact]
    public async Task OpenApiDocument_DescribesContactsApi()
    {
        var json = await app.CreateClient().GetStringAsync("/openapi/v1.json");
        Assert.Contains("/api/contacts", json);
    }

    // ---------- (4.7) CSV ----------

    [Fact]
    public async Task Export_IsUtf8WithBom()
    {
        var client = await AdminAsync();

        var response = await client.GetAsync("/Contacts/Export");
        var bytes = await response.Content.ReadAsByteArrayAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/csv", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3).ToArray());
    }

    // ---------- (4.10) health ----------

    [Fact]
    public async Task Health_IsHealthy_WithoutLogin()
    {
        var response = await app.CreateClient().GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("\"status\":\"Healthy\"", await response.Content.ReadAsStringAsync());
    }
}
