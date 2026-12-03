using System.Security.Claims;

namespace itoscon.Services;

// ชื่อผู้ใช้ที่ login อยู่ ใช้บันทึกว่าใครเป็นคนแก้ (เช่น ประวัติเงินเดือน)
public interface ICurrentUser
{
    string? Name { get; }
}

public class HttpCurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    public string? Name => accessor.HttpContext?.User.FindFirstValue(ClaimTypes.Name);
}
