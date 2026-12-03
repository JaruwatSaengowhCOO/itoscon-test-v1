namespace itoscon.Models;

// (3.6) ประวัติเงินเดือน 1 แถว = เปลี่ยน 1 ครั้ง (ไม่แก้ไขย้อนหลัง)
// แถวใหม่ถูกสร้างใน AppDbContext.SaveChanges เมื่อ Contact.Salary เปลี่ยน
// หรือใน INSERT ... SELECT ตอนปรับเงินเดือนทั้งแผนก (3.5)
public class SalaryHistory : IAuditable
{
    public int Id { get; set; }

    public int ContactId { get; set; }
    public Contact Contact { get; set; } = null!;

    public decimal? OldSalary { get; set; }
    public decimal? NewSalary { get; set; }

    // ที่มาของการเปลี่ยน (ค่าใน SalaryChangeSource) — เก็บเป็นรหัส แล้วแปลเป็นไทย/อังกฤษตอนแสดง
    public string Source { get; set; } = SalaryChangeSource.Edit;

    // เปอร์เซ็นต์ที่ปรับ (เฉพาะการปรับทั้งแผนก)
    public decimal? Percent { get; set; }

    // ชื่อผู้แก้ ณ ตอนนั้น (เก็บเป็นข้อความ ไม่ผูก FK เพื่อให้อยู่ได้แม้ผู้แก้ถูกลบหรือเปลี่ยนชื่อ)
    public string? ChangedBy { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public static class SalaryChangeSource
{
    public const string Initial = "Initial";       // ค่าที่มีอยู่ก่อนเริ่มเก็บประวัติ (เติมใน migration)
    public const string Create = "Create";         // ตั้งตอนเพิ่มพนักงาน
    public const string Edit = "Edit";             // แก้ในหน้าแก้ไข
    public const string BulkAdjust = "BulkAdjust"; // ปรับทั้งแผนก x% (3.5)
}
