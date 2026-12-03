namespace itoscon.Models;

// ข้อมูลหน้ารายละเอียด (Select เฉพาะคอลัมน์ที่แสดง ไม่ดึง Password)
public record ContactDetailsItem(
    int Id,
    string FirstName,
    string LastName,
    string Phone,
    string Email,
    decimal? Salary,
    string? DivisionName,
    string? DepartmentName,
    string? TeamName,
    string? RoleName,
    string? SubRoleName,
    int? ManagerId,
    string? ManagerName,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    bool CanSeeSalary = true, // (4.2)
    DateTime? LockedUntilUtc = null) // (4.3) ล็อกอยู่ถึงเมื่อไร (null = ไม่ได้ล็อก)
{
    public string FullName => $"{FirstName} {LastName}";

    public string? TeamPath => TeamName is null
        ? null
        : string.Join(" / ", new[] { DivisionName, DepartmentName, TeamName }.Where(x => !string.IsNullOrEmpty(x)));
}

// ลูกน้องที่รายงานตรงถึงหัวหน้าคนนี้
public record SubordinateItem(int Id, string FullName, string? RoleName);

// (3.6) ประวัติเงินเดือน 1 แถว
public record SalaryHistoryItem(
    DateTime ChangedAt,
    decimal? OldSalary,
    decimal? NewSalary,
    string Source,
    decimal? Percent,
    string? ChangedBy);

public record ContactDetailsViewModel(
    ContactDetailsItem Contact,
    List<SubordinateItem> Subordinates,
    List<SalaryHistoryItem> SalaryHistory);

// (3.3) แถวในหน้ารายชื่อคนที่ถูกลบ
public record DeletedContactItem(int Id, string FullName, string Email, string? TeamName, DateTime? DeletedAt);
