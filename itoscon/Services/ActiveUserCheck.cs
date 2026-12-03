using System.Security.Claims;
using itoscon.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;

namespace itoscon.Services;

// (3.3) คนที่ถูกลบต้องใช้งานต่อไม่ได้ แม้จะ login ค้างไว้ก่อนถูกลบ (cookie อายุ 8 ชม.)
// เช็คกับ DB ทุก 5 นาทีต่อ session แทนทุก request เพื่อไม่เพิ่ม query ให้ทุกหน้า
public static class ActiveUserCheck
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);
    private const string CheckedAtKey = "itoscon.checkedAt";

    public static async Task ValidateAsync(CookieValidatePrincipalContext context)
    {
        var now = DateTimeOffset.UtcNow;
        if (context.Properties.Items.TryGetValue(CheckedAtKey, out var raw) &&
            long.TryParse(raw, out var ticks) &&
            now - new DateTimeOffset(ticks, TimeSpan.Zero) < Interval)
            return;

        var db = context.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
        var idText = context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);

        // query filter ตัดคนที่ IsDeleted ออกให้แล้ว: ไม่เจอ = ถูกลบ (หรือไม่มีอยู่จริง)
        var active = int.TryParse(idText, out var id) &&
                     await db.Contacts.AsNoTracking().AnyAsync(c => c.Id == id);

        if (!active)
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return;
        }

        context.Properties.Items[CheckedAtKey] = now.UtcTicks.ToString();
        context.ShouldRenew = true; // เขียน cookie ใหม่พร้อมเวลาที่เช็คล่าสุด
    }
}
