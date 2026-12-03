namespace itoscon.Models;

// (3.2) ตารางที่ต้องมีเวลาสร้าง/แก้ไขล่าสุด — ค่าเป็น UTC ตั้งให้อัตโนมัติใน AppDbContext.SaveChanges
// หมายเหตุ: ExecuteUpdateAsync / SQL ดิบ ไม่ผ่าน SaveChanges ต้องตั้ง UpdatedAt เองในคำสั่งนั้น
public interface IAuditable
{
    DateTime CreatedAt { get; set; }
    DateTime UpdatedAt { get; set; }
}
