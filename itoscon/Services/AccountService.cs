using itoscon.Data;
using itoscon.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace itoscon.Services;

public enum LoginStatus { Success, Invalid, LockedOut }
public record LoginResult(LoginStatus Status, Contact? Contact = null, DateTime? LockedUntilUtc = null);

public enum ChangePasswordStatus { Success, WrongCurrentPassword, LockedOut, NotFound }
public record ChangePasswordResult(ChangePasswordStatus Status, DateTime? LockedUntilUtc = null);

// (4.3) ตรวจรหัสผ่าน + ล็อกบัญชี "ต่อบัญชี" (ไม่ใช่ต่อ IP แบบ rate limiter)
//   ผิดครบ 5 ครั้งติดกัน → ล็อก 15 นาที (ระหว่างล็อกไม่ตรวจรหัสผ่านเลย แม้จะถูก)
//   login สำเร็จ → นับใหม่จาก 0
// นับด้วย ExecuteUpdate (UPDATE ... SET AccessFailedCount = AccessFailedCount + 1) ฝั่ง SQL
// จึงไม่หายแม้มีคนยิงพร้อมกันหลาย request (อ่าน-บวก-เขียนใน C# จะนับตกหล่น)
public class AccountService(AppDbContext db, TimeProvider clock)
{
    public const int MaxFailedAttempts = 5;
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);

    private readonly PasswordHasher<Contact> _hasher = new();

    // hash ไว้ตรวจกับอีเมลที่ไม่มีในระบบ ให้ใช้เวลาพอ ๆ กับอีเมลที่มีจริง (กันเดาอีเมลจากเวลาตอบ)
    private static readonly string DummyHash = new PasswordHasher<Contact>().HashPassword(new Contact(), "dummy-password");

    private DateTime UtcNow => clock.GetUtcNow().UtcDateTime;

    public async Task<LoginResult> CheckPasswordAsync(string email, string password)
    {
        var contact = await db.Contacts.AsNoTracking().FirstOrDefaultAsync(c => c.Email == email);
        if (contact is null)
        {
            _hasher.VerifyHashedPassword(new Contact(), DummyHash, password);
            return new(LoginStatus.Invalid);
        }
        return await VerifyAsync(contact, password);
    }

    public async Task<ChangePasswordResult> ChangePasswordAsync(int contactId, string currentPassword, string newPassword)
    {
        var contact = await db.Contacts.AsNoTracking().FirstOrDefaultAsync(c => c.Id == contactId);
        if (contact is null) return new(ChangePasswordStatus.NotFound);

        // รหัสเดิมผิดก็นับเป็นความพยายามที่ล้มเหลวด้วย: คนที่แอบใช้เครื่องที่ login ค้างไว้จะเดารหัสเดิมได้ไม่เกิน 5 ครั้ง
        var check = await VerifyAsync(contact, currentPassword);
        switch (check.Status)
        {
            case LoginStatus.LockedOut: return new(ChangePasswordStatus.LockedOut, check.LockedUntilUtc);
            case LoginStatus.Invalid: return new(ChangePasswordStatus.WrongCurrentPassword);
        }

        var hash = _hasher.HashPassword(contact, newPassword);
        var now = UtcNow;
        await db.Contacts.Where(c => c.Id == contactId).ExecuteUpdateAsync(s => s
            .SetProperty(c => c.Password, hash)
            .SetProperty(c => c.AccessFailedCount, 0)
            .SetProperty(c => c.LockoutEnd, (DateTime?)null)
            .SetProperty(c => c.UpdatedAt, now)); // ExecuteUpdate ไม่ผ่าน SaveChanges ต้องตั้งเอง (3.2)
        return new(ChangePasswordStatus.Success);
    }

    // Admin ปลดล็อกให้ก่อนครบ 15 นาที
    public Task<int> UnlockAsync(int contactId) =>
        db.Contacts.Where(c => c.Id == contactId).ExecuteUpdateAsync(s => s
            .SetProperty(c => c.AccessFailedCount, 0)
            .SetProperty(c => c.LockoutEnd, (DateTime?)null));

    private async Task<LoginResult> VerifyAsync(Contact contact, string password)
    {
        var now = UtcNow;
        if (contact.LockoutEnd is DateTime lockedUntil && lockedUntil > now)
            return new(LoginStatus.LockedOut, LockedUntilUtc: lockedUntil);

        var result = string.IsNullOrEmpty(contact.Password)
            ? PasswordVerificationResult.Failed
            : _hasher.VerifyHashedPassword(contact, contact.Password, password);

        if (result == PasswordVerificationResult.Failed)
        {
            var row = db.Contacts.Where(c => c.Id == contact.Id);
            await row.ExecuteUpdateAsync(s => s.SetProperty(c => c.AccessFailedCount, c => c.AccessFailedCount + 1));

            // ครบกำหนด → ล็อก และเริ่มนับใหม่ (พ้นเวลาล็อกแล้วได้โอกาสใหม่อีก 5 ครั้ง)
            var lockUntil = now + LockoutDuration;
            var locked = await row
                .Where(c => c.AccessFailedCount >= MaxFailedAttempts)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(c => c.LockoutEnd, lockUntil)
                    .SetProperty(c => c.AccessFailedCount, 0));

            return locked > 0
                ? new(LoginStatus.LockedOut, LockedUntilUtc: lockUntil)
                : new(LoginStatus.Invalid);
        }

        // สำเร็จ: ล้างตัวนับ (เฉพาะเมื่อมีค่าค้าง) และ hash ใหม่ถ้า hash เดิมใช้รูปแบบเก่า
        if (contact.AccessFailedCount > 0 || contact.LockoutEnd is not null)
        {
            await db.Contacts.Where(c => c.Id == contact.Id).ExecuteUpdateAsync(s => s
                .SetProperty(c => c.AccessFailedCount, 0)
                .SetProperty(c => c.LockoutEnd, (DateTime?)null));
        }
        if (result == PasswordVerificationResult.SuccessRehashNeeded)
        {
            var rehash = _hasher.HashPassword(contact, password);
            await db.Contacts.Where(c => c.Id == contact.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.Password, rehash));
        }
        return new(LoginStatus.Success, contact);
    }
}
