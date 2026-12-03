using System.ComponentModel.DataAnnotations;

namespace itoscon.Models.Api;

// (4.9) รูปแบบข้อมูลที่ API ส่งออก — แยกจาก entity: ไม่มี Password, RowVersion, สถานะล็อก ฯลฯ
// เปลี่ยนโครงตารางในอนาคตได้โดยไม่ทำให้คนที่เรียก API พัง

/// <summary>พนักงาน 1 คน</summary>
public record ContactDto(
    int Id,
    string FirstName,
    string LastName,
    string Email,
    string Phone,
    string? Division,
    string? Department,
    string? Team,
    string? Role,
    string? SubRole,
    string? ManagerName,
    decimal? Salary,
    bool SalaryVisible);

/// <summary>ผลลัพธ์แบบแบ่งหน้า</summary>
public record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount, int TotalPages);

/// <summary>พารามิเตอร์ค้นหา/แบ่งหน้าของ GET /api/contacts</summary>
public class ContactQuery
{
    /// <summary>คำค้น (หลายคำคั่นด้วยช่องว่าง ทุกคำต้องตรงอย่างน้อยหนึ่งช่อง)</summary>
    [StringLength(200)]
    public string? Search { get; set; }

    public int? DivisionId { get; set; }
    public int? DepartmentId { get; set; }
    public int? TeamId { get; set; }
    public int? RoleId { get; set; }

    /// <summary>name | lastName | team | salary</summary>
    [RegularExpression("^(name|lastName|team|salary)$")]
    public string Sort { get; set; } = "name";

    public bool Desc { get; set; }

    [Range(1, int.MaxValue)]
    public int Page { get; set; } = 1;

    /// <summary>จำนวนต่อหน้า 1–100</summary>
    [Range(1, 100)]
    public int PageSize { get; set; } = 20;
}
