using itoscon.Data;
using itoscon.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace itoscon.Controllers;

[Authorize]
public class DashboardController(AppDbContext db) : Controller
{
    // GET: /Dashboard
    // ทุกตัวเลขคำนวณใน SQL ด้วย subquery COUNT ต่อแถว ทีมที่ไม่มีคนจะได้ 0 (ไม่หายไป)
    public async Task<IActionResult> Index()
    {
        var divisions = await db.Divisions.AsNoTracking()
            .OrderBy(d => d.Name)
            .Select(d => new DivisionCountRow(
                d.Name,
                db.Contacts.Count(c => c.Team != null && c.Team.Department.DivisionId == d.Id)))
            .ToListAsync();

        var departments = await db.Departments.AsNoTracking()
            .OrderBy(d => d.Division.Name).ThenBy(d => d.Name)
            .Select(d => new DepartmentCountRow(
                d.Division.Name,
                d.Name,
                db.Contacts.Count(c => c.Team != null && c.Team.DepartmentId == d.Id)))
            .ToListAsync();

        var teams = await db.Teams.AsNoTracking()
            .OrderBy(tm => tm.Department.Division.Name).ThenBy(tm => tm.Department.Name).ThenBy(tm => tm.Name)
            .Select(tm => new TeamCountRow(
                tm.Department.Division.Name,
                tm.Department.Name,
                tm.Name,
                db.Contacts.Count(c => c.TeamId == tm.Id)))
            .ToListAsync();

        var unassigned = await db.Contacts.AsNoTracking().CountAsync(c => c.TeamId == null);

        return View(new DashboardViewModel(divisions, departments, teams, unassigned));
    }
}
