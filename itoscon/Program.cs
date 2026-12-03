using itoscon.Data;
using itoscon.Services;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Threading.RateLimiting;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddLocalization(options => options.ResourcesPath = "Resources");
builder.Services.AddControllersWithViews()
    .AddViewLocalization()
    .AddDataAnnotationsLocalization();
// ให้ Razor แสดงภาษาไทยตรง ๆ แทนการแปลงเป็น &#xE01; ...
builder.Services.Configure<Microsoft.Extensions.WebEncoders.WebEncoderOptions>(o =>
    o.TextEncoderSettings = new System.Text.Encodings.Web.TextEncoderSettings(System.Text.Unicode.UnicodeRanges.All));
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("Default"),
        sql => sql.EnableRetryOnFailure()));

// Cookie authentication: ถ้ายังไม่ login จะถูกส่งไปหน้า Login
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/Authent/Login";
        options.LogoutPath = "/Authent/Logout";
        // (4.1) login แล้วแต่ไม่มีสิทธิ์ → หน้าแจ้ง 403 (เดิมส่งกลับหน้า Login ซึ่งเด้งไปหน้ารายชื่อ ทำให้งง)
        options.AccessDeniedPath = "/Authent/AccessDenied";
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;
        // (3.3) เตะคนที่ถูกลบออกจากระบบ แม้ cookie ยังไม่หมดอายุ
        options.Events.OnValidatePrincipal = ActiveUserCheck.ValidateAsync;

        // (4.9) /api/* ตอบเป็นรหัสสถานะ ไม่ redirect ไปหน้า HTML (โปรแกรมที่เรียก API อ่านหน้า Login ไม่ได้)
        options.Events.OnRedirectToLogin = context =>
        {
            if (IsApi(context.Request)) context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            else context.Response.Redirect(context.RedirectUri);
            return Task.CompletedTask;
        };
        options.Events.OnRedirectToAccessDenied = context =>
        {
            if (IsApi(context.Request)) context.Response.StatusCode = StatusCodes.Status403Forbidden;
            else context.Response.Redirect(context.RedirectUri);
            return Task.CompletedTask;
        };
        static bool IsApi(HttpRequest request) => request.Path.StartsWithSegments("/api");

        options.Cookie.HttpOnly = true;      // JavaScript เข้าถึง cookie ไม่ได้
        options.Cookie.SameSite = SameSiteMode.Lax;
        // Production ต้องใช้ HTTPS เท่านั้น; Development ใช้ตามโปรโตคอลที่เปิด (http/https)
        options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
            ? CookieSecurePolicy.SameAsRequest
            : CookieSecurePolicy.Always;
    });
// (4.1) สิทธิ์ Admin: ใช้ [Authorize(Policy = Policies.Admin)] กับหน้าองค์กร การลบ และงานที่กระทบหลายคน
builder.Services.AddAuthorization(options =>
    options.AddPolicy(Policies.Admin, policy => policy.RequireAuthenticatedUser().RequireRole(Policies.AdminRole)));

// Rate limit: จำกัดการพยายาม login ต่อ IP ในช่วง 15 นาที (กันยิงสุ่มหลายบัญชีจากที่เดียว)
// (4.3) การเดารหัสของบัญชีเดียวถูกกันด้วยการล็อกบัญชีแล้ว จึงเพิ่มค่าเริ่มต้นจาก 5 เป็น 20
// (คนในออฟฟิศเดียวกันมักออกเน็ตด้วย IP เดียว 5 ครั้งต่อ 15 นาทีน้อยเกินไปสำหรับทั้งออฟฟิศ)
// ปรับได้ที่ Security:LoginAttemptsPerIp
var loginAttemptsPerIp = builder.Configuration.GetValue("Security:LoginAttemptsPerIp", 20);
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("login", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = loginAttemptsPerIp,
                Window = TimeSpan.FromMinutes(15),
                QueueLimit = 0
            }));
    options.OnRejected = async (context, token) =>
    {
        var t = context.HttpContext.RequestServices.GetRequiredService<itoscon.Services.IStaticText>();
        context.HttpContext.Response.ContentType = "text/plain; charset=utf-8";
        await context.HttpContext.Response.WriteAsync(t["err.tooManyLogin"], token);
    };
});

builder.Services.AddSingleton<itoscon.Services.IStaticText, itoscon.Services.StaticText>();
// (3.6) ให้ AppDbContext รู้ชื่อผู้ใช้ที่กำลังแก้ข้อมูล
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUser, HttpCurrentUser>();
// (4.6) query/บันทึกของพนักงาน: Scoped = 1 instance ต่อ request ใช้ DbContext ตัวเดียวกับ controller
builder.Services.AddScoped<ContactService>();
// (4.3) ตรวจรหัสผ่าน/ล็อกบัญชี; TimeProvider ให้ test เลื่อนเวลาได้โดยไม่ต้องรอ 15 นาทีจริง
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<AccountService>();
builder.Services.AddScoped<ContactImportService>(); // (4.8)
builder.Services.AddScoped<LeaveService>();         // (capstone) ระบบการลา
// (4.10) health check: GET /health ตรวจการเชื่อมต่อฐานข้อมูล (ใช้กับ Docker / load balancer / monitoring)
builder.Services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("database");

// (4.9) เอกสาร OpenAPI ของ /api/* (สร้างจาก attribute ใน ContactsApiController) → GET /openapi/v1.json
builder.Services.AddOpenApi();

var app = builder.Build();
Loc.Current = app.Services.GetRequiredService<IStaticText>();

// สร้าง/อัปเดตฐานข้อมูลด้วย EF Core Migrations และสร้างผู้ดูแลเริ่มต้น (ถ้าตั้งค่าไว้)
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    db.Database.Migrate();
    DbInitializer.SeedInitialAdmin(db, builder.Configuration);

    // (3.7) คำสั่งสำหรับข้อมูลทดสอบ/วัดเวลา: ทำเสร็จแล้วปิดโปรแกรม ไม่เปิดเว็บ
    //   dotnet run --project itoscon -- --seed-demo 10000 | --benchmark | --remove-demo
    var seedIndex = Array.IndexOf(args, "--seed-demo");
    if (seedIndex >= 0)
    {
        var count = seedIndex + 1 < args.Length && int.TryParse(args[seedIndex + 1], out var n) ? n : 10_000;
        await DemoData.SeedAsync(db, count);
        return;
    }
    if (args.Contains("--benchmark"))
    {
        await DemoData.BenchmarkAsync(db);
        return;
    }
    if (args.Contains("--remove-demo"))
    {
        await DemoData.RemoveAsync(db);
        return;
    }
}

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseRouting();
var supportedCultures = new[] { new CultureInfo("th-TH"), new CultureInfo("en-US") };
app.UseRequestLocalization(new RequestLocalizationOptions
{
    DefaultRequestCulture = new RequestCulture("th-TH"),
    SupportedCultures = supportedCultures,
    SupportedUICultures = supportedCultures
});

app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapStaticAssets();
app.MapOpenApi();          // (4.9) /openapi/v1.json
app.MapHealthChecks("/health", HealthResponse.Options).AllowAnonymous(); // (4.10) ไม่ต้อง login
app.MapControllers();      // (4.9) controller ที่ใช้ attribute route เช่น /api/contacts (ใช้แหล่ง endpoint ร่วมกับ MapControllerRoute ไม่เกิดซ้ำ)

// หน้าแรกของระบบคือหน้า Login
app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Authent}/{action=Login}/{id?}")
    .WithStaticAssets();

// ใส่แค่ชื่อ controller (/Leave, /Contacts) → ไปที่ Index
// route แรกตั้ง action เริ่มต้นเป็น Login ทำให้ /Leave กลายเป็น Leave/Login ซึ่งไม่มี → 404
// route นี้มาทีหลัง จึงไม่กระทบ "/" (ยังเป็นหน้า Login) และลิงก์ที่ระบบสร้างยังเหมือนเดิม
app.MapControllerRoute(
    name: "controllerIndex",
    pattern: "{controller}/{action=Index}/{id?}")
    .WithStaticAssets();

app.Run();

// (4.5) ให้ WebApplicationFactory<Program> ในโปรเจกต์ itoscon.Tests อ้างถึงคลาส Program ได้
public partial class Program;
