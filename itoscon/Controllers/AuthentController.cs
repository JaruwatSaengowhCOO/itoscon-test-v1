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

public class AuthentController(AccountService accounts, IStaticText t) : Controller
{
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

        // (4.3) ตรวจรหัสผ่าน + นับครั้งที่ผิด/ล็อกบัญชี อยู่ใน AccountService
        var result = await accounts.CheckPasswordAsync(model.Email.Trim(), model.Password);
        if (result.Status == LoginStatus.LockedOut)
        {
            ModelState.AddModelError(string.Empty, string.Format(t["login.locked"], DisplayTime.Format(result.LockedUntilUtc!.Value)));
            return View(model);
        }
        if (result.Status != LoginStatus.Success)
        {
            ModelState.AddModelError(string.Empty, t["login.invalid"]);
            return View(model);
        }
        var contact = result.Contact!;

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

    // GET: /Authent/ChangePassword  (4.3) เปลี่ยนรหัสผ่านของตัวเอง
    [Authorize]
    [HttpGet]
    public IActionResult ChangePassword() => View(new ChangePasswordViewModel());

    [Authorize]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ChangePassword(ChangePasswordViewModel model)
    {
        if (ModelState.IsValid && model.NewPassword == model.CurrentPassword)
            ModelState.AddModelError(nameof(model.NewPassword), t["err.newPasswordSameAsOld"]);
        if (!ModelState.IsValid) return View(model);

        var userId = User.UserId();
        if (userId is null) return Forbid();

        var result = await accounts.ChangePasswordAsync(userId.Value, model.CurrentPassword, model.NewPassword);
        switch (result.Status)
        {
            case ChangePasswordStatus.Success:
                TempData["Message"] = t["msg.passwordChanged"];
                return RedirectToAction("Index", "Contacts");

            case ChangePasswordStatus.WrongCurrentPassword:
                ModelState.AddModelError(nameof(model.CurrentPassword), t["err.currentPasswordWrong"]);
                return View(model);

            default:
                // ใส่รหัสเดิมผิดจนบัญชีถูกล็อก (หรือบัญชีหายไป) → ออกจากระบบทันที
                await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                TempData["Message"] = result.LockedUntilUtc is DateTime until
                    ? string.Format(t["login.locked"], DisplayTime.Format(until))
                    : t["msg.loggedOut"];
                return RedirectToAction(nameof(Login));
        }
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