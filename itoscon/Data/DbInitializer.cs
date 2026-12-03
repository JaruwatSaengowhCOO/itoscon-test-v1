using itoscon.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace itoscon.Data;

// โครงสร้างตารางจัดการด้วย EF Core Migrations (โฟลเดอร์ Migrations) — คลาสนี้ทำแค่ seed ข้อมูลเริ่มต้น
public static class DbInitializer
{
    // สร้างผู้ใช้ภายในคนแรก เฉพาะตอนที่ตารางว่าง และตั้งค่า InitialAdmin ไว้
    public static void SeedInitialAdmin(AppDbContext db, IConfiguration config)
    {
        var email = config["InitialAdmin:Email"];
        var password = config["InitialAdmin:Password"];
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password)) return;
        email = email.Trim();

        // นับรวมคนที่ถูกลบ (soft delete) ด้วย: "ตารางว่าง" จริง ๆ เท่านั้นถึงจะสร้าง admin
        if (db.Contacts.IgnoreQueryFilters().Any())
        {
            // (4.1) มีข้อมูลอยู่แล้ว: ให้บัญชีตาม InitialAdmin:Email เป็น Admin เสมอ (กันระบบไม่มี Admin เลย)
            db.Contacts.Where(c => c.Email == email && !c.IsAdmin)
                .ExecuteUpdate(s => s.SetProperty(c => c.IsAdmin, true));
            return;
        }

        var admin = new Contact
        {
            FirstName = "Admin",
            LastName = "System",
            Phone = "0000000000",
            Email = email,
            IsAdmin = true
        };
        admin.Password = new PasswordHasher<Contact>().HashPassword(admin, password);
        db.Contacts.Add(admin);
        db.SaveChanges();
    }
}
