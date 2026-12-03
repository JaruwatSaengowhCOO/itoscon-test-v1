using itoscon.Data;
using itoscon.Models;
using itoscon.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace itoscon.Controllers;

public class AuthentController(AppDbContext db, IStaticText t) : Controller
{
    private readonly PasswordHasher<Contact> _hasher = new();

    [AllowAnonymous]
    [HttpGet]
    public IActionResult Login(string? returnUrl = null)
    {
        if (User.Identity?.IsAuthenticated == true)
            return RedirectToAction("Index", "Contacts");

        ViewData["ReturnUrl"] = returnUrl;
        return View(new LoginViewModel());
    }

    // POST: /Authent/Login
    [AllowAnonymous]
    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("login")]
    public async Task<IActionResult> Login(LoginViewModel model, string? returnUrl = null)
    {
        ViewData["ReturnUrl"] = returnUrl;
        if (!ModelState.IsValid) return View(model);

        var email = model.Email.Trim();
        // collation ของ SQL Server ไม่สนตัวพิมพ์เล็ก/ใหญ่อยู่แล้ว เทียบตรง ๆ จึงใช้ IX_Contacts_Email ได้
        // (ถ้าใช้ ToLower() ฝั่ง SQL จะต้องแปลงทุกแถวก่อนเทียบ ทำให้ใช้ index ไม่ได้)
        // (3.7) อ่านอย่างเดียว (แค่ตรวจรหัสผ่าน) ไม่ต้องให้ EF ติดตาม
        var contact = await db.Contacts.AsNoTracking().FirstOrDefaultAsync(c => c.Email == email);

        if (contact is null || string.IsNullOrEmpty(contact.Password) ||
            _hasher.VerifyHashedPassword(contact, contact.Password, model.Password) == PasswordVerificationResult.Failed)
        {
            ModelState.AddModelError(string.Empty, t["login.invalid"]);
            return View(model);
        }

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, contact.Id.ToString()),
            new(ClaimTypes.Name, $"{contact.FirstName} {contact.LastName}"),
            new(ClaimTypes.Email, contact.Email)
        };
        // (4.1) สิทธิ์ Admin เป็น role claim → ใช้กับ [Authorize(Policy = Policies.Admin)] และ User.IsInRole
        if (contact.IsAdmin)
            claims.Add(new Claim(ClaimTypes.Role, Policies.AdminRole));
        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));

        if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl))
            return Redirect(returnUrl);

        return RedirectToAction("Index", "Contacts");
    }

    // GET: /Authent/AccessDenied  (4.1) login แล้วแต่ไม่มีสิทธิ์เข้าหน้านั้น
    [Authorize]
    [HttpGet]
    public IActionResult AccessDenied()
    {
        Response.StatusCode = StatusCodes.Status403Forbidden;
        return View();
    }

    // POST: /Authent/Logout
    [Authorize]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        TempData["Message"] = t["msg.loggedOut"];
        return RedirectToAction(nameof(Login));
    }
}