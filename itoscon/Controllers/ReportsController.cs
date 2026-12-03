using itoscon.Data;
using itoscon.Models;
using itoscon.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace itoscon.Controllers;

[Authorize]
public class ReportsController(AppDbContext db) : Controller
{
    // GET: /Reports/Salary  (2.2) — (4.2) เงินเดือนรวม/เฉลี่ยของทุกคน: เฉพาะ Admin
    [Authorize(Policy = Policies.Admin)]
    // คนที่ยังไม่มีทีมจัดเป็นกลุ่มแยก (Division/Department = null) แทนการตัดทิ้ง
    public async Task<IActionResult> Salary()
    {
        var rows = await db.Contacts.AsNoTracking()
            .Where(c => c.Salary != null)
            .GroupBy(c => new
            {
                Division = c.Team == null ? null : c.Team.Department.Division.Name,
                Department = c.Team == null ? null : c.Team.Department.Name
            })
            .OrderBy(g => g.Key.Division == null).ThenBy(g => g.Key.Division).ThenBy(g => g.Key.Department)
            .Select(g => new SalaryRow(
                g.Key.Division,
                g.Key.Department,
                g.Count(),
                g.Sum(c => c.Salary) ?? 0m,
                g.Average(c => c.Salary),
                g.Min(c => c.Salary),
                g.Max(c => c.Salary)))
            .ToListAsync();

        return View(rows);
    }

    // GET: /Reports/TopEarners  (2.3)
    // ใช้ SQL ดิบ 1 query: ROW_NUMBER() OVER (PARTITION BY ฝ่าย ORDER BY เงินเดือน DESC) แล้วกรอง <= 5
    // (EF Core ไม่มี LINQ สำหรับ window function จึงใช้ Database.SqlQuery แบบมีพารามิเตอร์ที่ไม่ต้องใส่)
    [Authorize(Policy = Policies.Admin)] // (4.2) รายชื่อคนเงินเดือนสูงสุดพร้อมยอดเงิน: เฉพาะ Admin
    public async Task<IActionResult> TopEarners()
    {
        var rows = await db.Database.SqlQuery<TopEarnerSqlRow>($"""
            SELECT DivisionId, DivisionName, RowNo, FullName, DepartmentName, TeamName, Salary
            FROM (
                SELECT dv.Id AS DivisionId,
                       dv.Name AS DivisionName,
                       ROW_NUMBER() OVER (PARTITION BY dv.Id ORDER BY c.Salary DESC, c.Id) AS RowNo,
                       c.FirstName + ' ' + c.LastName AS FullName,
                       dp.Name AS DepartmentName,
                       tm.Name AS TeamName,
                       c.Salary AS Salary
                FROM Contacts AS c
                INNER JOIN Teams AS tm ON tm.Id = c.TeamId
                INNER JOIN Departments AS dp ON dp.Id = tm.DepartmentId
                INNER JOIN Divisions AS dv ON dv.Id = dp.DivisionId
                WHERE c.Salary IS NOT NULL
                  AND c.IsDeleted = 0  -- (3.3) SQL ดิบไม่ได้ global query filter ต้องกรองเอง
            ) AS ranked
            WHERE ranked.RowNo <= 5
            ORDER BY ranked.DivisionName, ranked.RowNo
            """).ToListAsync();

        var divisions = await db.Divisions.AsNoTracking()
            .OrderBy(d => d.Name)
            .Select(d => new { d.Id, d.Name })
            .ToListAsync();

        var result = divisions.Select(d => new DivisionTopEarners(
            d.Name,
            rows.Where(r => r.DivisionId == d.Id)
                .Select(r => new TopEarnerRow(
                    (int)r.RowNo, r.FullName, r.DepartmentName, r.TeamName, r.Salary))
                .ToList())).ToList();

        return View(result);
    }

    // GET: /Reports/RoleStats  (2.6)
    public async Task<IActionResult> RoleStats()
    {
        var roles = await db.Roles.AsNoTracking()
            .OrderBy(r => r.Name)
            .Select(r => new RoleStatRow(r.Id, r.Name, db.Contacts.Count(c => c.RoleId == r.Id)))
            .ToListAsync();

        var subRoles = await db.SubRoles.AsNoTracking()
            .OrderBy(s => s.Name)
            .Select(s => new SubRoleStatRow(
                s.Id,
                s.Name,
                s.Role == null ? null : s.Role.Name,
                db.Contacts.Count(c => c.SubRoleId == s.Id)))
            .ToListAsync();

        return View(new RoleStatsViewModel(roles, subRoles));
    }
}
