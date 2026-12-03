namespace itoscon.Models;

// ---- 2.1 Dashboard ----
public record DivisionCountRow(string Name, int Count);
public record DepartmentCountRow(string DivisionName, string Name, int Count);
public record TeamCountRow(string DivisionName, string DepartmentName, string Name, int Count);
public record DashboardViewModel(
    List<DivisionCountRow> Divisions,
    List<DepartmentCountRow> Departments,
    List<TeamCountRow> Teams,
    int UnassignedCount);

// ---- 2.2 เงินเดือนต่อแผนก (คนที่ยังไม่มีทีมอยู่กลุ่ม "ยังไม่สังกัดทีม" ซึ่ง DivisionName/DepartmentName เป็น null) ----
public record SalaryRow(
    string? DivisionName,
    string? DepartmentName,
    int Count,
    decimal Sum,
    decimal? Average,
    decimal? Min,
    decimal? Max);

// ---- 2.3 Top 5 ต่อฝ่าย (ผลจาก SQL ROW_NUMBER) ----
public class TopEarnerSqlRow
{
    public int DivisionId { get; set; }
    public string DivisionName { get; set; } = "";
    public long RowNo { get; set; }
    public string FullName { get; set; } = "";
    public string DepartmentName { get; set; } = "";
    public string TeamName { get; set; } = "";
    public decimal Salary { get; set; }
}
public record TopEarnerRow(int Rank, string FullName, string DepartmentName, string TeamName, decimal Salary);
public record DivisionTopEarners(string DivisionName, List<TopEarnerRow> Rows);

// ---- 2.6 จำนวนคนต่อ Role / SubRole ----
public record RoleStatRow(int Id, string Name, int UsedCount);
public record SubRoleStatRow(int Id, string Name, string? RoleName, int UsedCount);
public record RoleStatsViewModel(List<RoleStatRow> Roles, List<SubRoleStatRow> SubRoles);

// ---- 2.4 ผังองค์กร ----
public record PersonOption(int Id, string Name);
public record OrgRow(int Id, string Name, int? ManagerId, string? RoleName);
public record OrgNode(int Id, string Name, string? RoleName, List<OrgNode> Children)
{
    public int TotalCount => 1 + Children.Sum(c => c.TotalCount);
}
public class OrgCteRow
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public int? ManagerId { get; set; }
    public string? RoleName { get; set; }
    public int Depth { get; set; }
    public OrgRow ToOrgRow() => new(Id, Name, ManagerId, RoleName);
}
public record OrgChartViewModel(
    List<OrgNode> Roots,
    List<PersonOption> People,
    int? SelectedId,
    string Method,
    long ElapsedMs);
