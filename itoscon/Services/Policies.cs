using System.Security.Claims;

namespace itoscon.Services;

// (4.1) ชื่อสิทธิ์ที่ใช้ทั้งระบบ
public static class Policies
{
    // [Authorize(Policy = Policies.Admin)] — ต้องมี role claim "Admin" (ใส่ตอน login จาก Contact.IsAdmin)
    public const string Admin = "Admin";
    public const string AdminRole = "Admin";

    public static bool IsAdmin(this ClaimsPrincipal user) => user.IsInRole(AdminRole);

    public static int? UserId(this ClaimsPrincipal user) =>
        int.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
}
