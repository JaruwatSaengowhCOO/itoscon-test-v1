using System.Net;
using System.Text.RegularExpressions;
using itoscon.Data;
using itoscon.Tests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace itoscon.Tests.Integration;

// (4.5) เปิดเว็บทั้งระบบในหน่วยความจำ (WebApplicationFactory) ต่อกับ SQL Server จริงใน Testcontainers
// โปรแกรมรันเหมือนของจริงทุกขั้น: Migrate() ตอนเริ่ม, สร้าง Admin จาก InitialAdmin, middleware, cookie, antiforgery
public sealed class WebAppFixture : IAsyncLifetime
{
    public const string AdminEmail = "admin@itoscon.test";
    public const string AdminPassword = "Admin@1234";

    private readonly SqlServerFixture _sql = new();
    private WebApplicationFactory<Program> _factory = null!;
    public string ConnectionString { get; private set; } = "";

    public async Task InitializeAsync()
    {
        await _sql.InitializeAsync();
        ConnectionString = _sql.ConnectionString("itoscon_web_" + Guid.NewGuid().ToString("N")[..8]);

        // Program.cs อ่านค่าเหล่านี้จาก builder.Configuration ตอนสร้าง builder
        // ตัวแปรแวดล้อมถูกอ่านตั้งแต่ CreateBuilder จึงชัวร์กว่าการ override ทีหลัง
        Environment.SetEnvironmentVariable("ConnectionStrings__Default", ConnectionString);
        Environment.SetEnvironmentVariable("InitialAdmin__Email", AdminEmail);
        Environment.SetEnvironmentVariable("InitialAdmin__Password", AdminPassword);
        Environment.SetEnvironmentVariable("Security__LoginAttemptsPerIp", "10000"); // test login หลายรอบจาก "IP" เดียว

        _factory = new WebApplicationFactory<Program>(); // environment = Development เป็นค่าเริ่มต้นของ factory
        _ = _factory.Server; // เริ่มโปรแกรม (Migrate + สร้าง Admin) ตอนนี้เลย
    }

    public async Task DisposeAsync()
    {
        await _factory.DisposeAsync();
        await _sql.DisposeAsync();
    }

    // client แยก cookie กันต่อผู้ใช้; ไม่ตาม redirect อัตโนมัติ จะได้ตรวจปลายทางได้
    public HttpClient CreateClient() =>
        _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });

    public AppDbContext CreateDb() => SqlServerFixture.CreateContext(ConnectionString);

    public IServiceProvider Services => _factory.Services;
}

[CollectionDefinition(Name)]
public sealed class WebCollection : ICollectionFixture<WebAppFixture>
{
    public const string Name = "Web";
}

// ตัวช่วยส่งฟอร์มแบบเบราว์เซอร์: เปิดหน้าเพื่อเอา antiforgery token แล้วค่อย POST
public static partial class FormClient
{
    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenRegex();

    public static async Task<string> GetTokenAsync(this HttpClient client, string pageUrl)
    {
        var html = await client.GetStringAsync(pageUrl);
        var match = TokenRegex().Match(html);
        if (!match.Success) throw new InvalidOperationException($"No antiforgery token on {pageUrl}");
        return WebUtility.HtmlDecode(match.Groups[1].Value);
    }

    public static async Task<HttpResponseMessage> PostFormAsync(this HttpClient client, string pageUrl, string postUrl,
        Dictionary<string, string> fields)
    {
        fields["__RequestVerificationToken"] = await client.GetTokenAsync(pageUrl);
        return await client.PostAsync(postUrl, new FormUrlEncodedContent(fields));
    }

    public static Task<HttpResponseMessage> LoginAsync(this HttpClient client, string email, string password) =>
        client.PostFormAsync("/Authent/Login", "/Authent/Login",
            new Dictionary<string, string> { ["Email"] = email, ["Password"] = password });
}
