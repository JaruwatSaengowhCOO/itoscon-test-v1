using System.ComponentModel.DataAnnotations;

namespace itoscon.Models;

// (C.1) ประเภทการลา + สิทธิ์ต่อปี (วันทำงาน)
// ข้อมูลตั้งต้น 3 แถวใส่ด้วย HasData ใน AppDbContext → อยู่ใน migration (ย้อนกลับได้)
public class LeaveType
{
    public int Id { get; set; }

    // รหัสคงที่ (Sick / Personal / Vacation) ใช้หาข้อความไทย/อังกฤษ: leave.type.<Code>
    public string Code { get; set; } = string.Empty;

    public int DaysPerYear { get; set; }
}

public enum LeaveStatus
{
    Pending = 0,   // รอหัวหน้าอนุมัติ (นับเป็นวันที่ใช้ไปแล้ว เพื่อกันยื่นเกินสิทธิ์ระหว่างรอ)
    Approved = 1,
    Rejected = 2,
    Cancelled = 3  // ผู้ขอยกเลิกเองก่อนหัวหน้าตัดสิน
}

// (C.1) ใบลา 1 ใบ
public class LeaveRequest : IAuditable
{
    public int Id { get; set; }

    // ผู้ขอ
    public int ContactId { get; set; }
    public Contact Requester { get; set; } = null!;

    public int LeaveTypeId { get; set; }
    public LeaveType LeaveType { get; set; } = null!;

    // เก็บเป็นชนิด date ใน SQL Server (ไม่มีเวลา) — ลาเต็มวันเท่านั้น
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }

    // จำนวนวันทำงาน (จันทร์–ศุกร์) ในช่วงนี้ คำนวณครั้งเดียวตอนยื่น
    // เก็บไว้ในแถวเพื่อให้รายงานใช้ SUM บน SQL ได้เลย ไม่ต้องดึงมาคำนวณใน C#
    public int WorkingDays { get; set; }

    [MaxLength(500)]
    public string Reason { get; set; } = string.Empty;

    public LeaveStatus Status { get; set; } = LeaveStatus.Pending;

    // ผู้อนุมัติ/ปฏิเสธ (หัวหน้าตรง ณ เวลาที่ตัดสิน) และเวลาที่ตัดสิน (UTC)
    public int? ApproverId { get; set; }
    public Contact? Approver { get; set; }
    public DateTime? DecidedAt { get; set; }

    // (C.4) กันหัวหน้ากดอนุมัติ/ปฏิเสธซ้ำพร้อมกัน: UPDATE ... WHERE RowVersion = <ค่าที่หน้าเว็บได้ไป>
    [Timestamp]
    public byte[] RowVersion { get; set; } = [];

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public static class LeaveTypeCodes
{
    public const string Sick = "Sick";
    public const string Personal = "Personal";
    public const string Vacation = "Vacation";
}
