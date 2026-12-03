using System.Text.Json;
using itoscon.Data;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace itoscon.Services;

// (4.10) /health: เชื่อมต่อฐานข้อมูลได้ไหม
//   Healthy   (200) เชื่อมต่อได้ และ migration ครบ
//   Degraded  (200) เชื่อมต่อได้ แต่ยังมี migration ที่ยังไม่ลง
//   Unhealthy (503) เชื่อมต่อไม่ได้
// ใช้ CanConnectAsync ของ EF Core เอง (ไม่ต้องเพิ่ม package)
public class DatabaseHealthCheck(AppDbContext db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            if (!await db.Database.CanConnectAsync(cancellationToken))
                return HealthCheckResult.Unhealthy("Cannot connect to the database");

            var pending = (await db.Database.GetPendingMigrationsAsync(cancellationToken)).Count();
            return pending == 0
                ? HealthCheckResult.Healthy("Database reachable")
                : HealthCheckResult.Degraded($"{pending} pending migration(s)");
        }
        catch (Exception ex)
        {
            // ไม่ส่งรายละเอียด exception ออกไปกับ response (อาจมีชื่อเซิร์ฟเวอร์/connection string) — ดูใน log แทน
            return HealthCheckResult.Unhealthy("Database check failed", ex);
        }
    }
}

// ผลลัพธ์เป็น JSON อ่านง่าย (ค่าเริ่มต้นของ ASP.NET ตอบแค่คำว่า Healthy)
public static class HealthResponse
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static Task WriteAsync(HttpContext context, HealthReport report)
    {
        context.Response.ContentType = "application/json; charset=utf-8";
        var body = new
        {
            status = report.Status.ToString(),
            totalDurationMs = Math.Round(report.TotalDuration.TotalMilliseconds),
            checks = report.Entries.Select(e => new
            {
                name = e.Key,
                status = e.Value.Status.ToString(),
                description = e.Value.Description,
                durationMs = Math.Round(e.Value.Duration.TotalMilliseconds)
            })
        };
        return context.Response.WriteAsync(JsonSerializer.Serialize(body, Json));
    }

    public static readonly HealthCheckOptions Options = new() { ResponseWriter = WriteAsync };
}
