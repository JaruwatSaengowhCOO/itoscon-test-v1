using itoscon.Data;
using itoscon.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Diagnostics;

namespace itoscon.Controllers;

[Authorize]
public class OrgChartController(AppDbContext db) : Controller
{
    // GET: /OrgChart?rootId=5&method=tree|cte  (2.4)
    public async Task<IActionResult> Index(int? rootId, string method = "tree")
    {
        var people = await db.Contacts.AsNoTracking()
            .OrderBy(c => c.FirstName).ThenBy(c => c.LastName)
            .Select(c => new PersonOption(c.Id, c.FirstName + " " + c.LastName))
            .ToListAsync();

        var useCte = method == "cte" && rootId is int;
        var sw = Stopwatch.StartNew();
        List<OrgNode> roots;

        if (useCte)
        {
            // ส่วน recursive ห้ามใช้ OUTER JOIN จึงดึง RoleName ด้วย LEFT JOIN นอก CTE
            var rows = await db.Database.SqlQuery<OrgCteRow>($"""
                WITH tree AS (
                    SELECT c.Id, c.FirstName + ' ' + c.LastName AS Name, c.ManagerId, c.RoleId, 0 AS Depth
                    FROM Contacts AS c
                    WHERE c.Id = {rootId!.Value} AND c.IsDeleted = 0  -- (3.3) SQL ดิบต้องกรองคนที่ถูกลบเอง
                    UNION ALL
                    SELECT c.Id, c.FirstName + ' ' + c.LastName, c.ManagerId, c.RoleId, t.Depth + 1
                    FROM Contacts AS c
                    INNER JOIN tree AS t ON c.ManagerId = t.Id
                    WHERE t.Depth < 50 AND c.IsDeleted = 0
                )
                SELECT t.Id, t.Name, t.ManagerId, r.Name AS RoleName, t.Depth
                FROM tree AS t
                LEFT JOIN Roles AS r ON r.Id = t.RoleId
                OPTION (MAXRECURSION 100)
                """).ToListAsync();

            var childrenOf = rows
                .Where(r => r.ManagerId is not null && r.Depth > 0)
                .OrderBy(r => r.Name)
                .GroupBy(r => r.ManagerId!.Value)
                .ToDictionary(g => g.Key, g => g.Select(x => x.ToOrgRow()).ToList());

            roots = rows.Where(r => r.Depth == 0)
                .Select(r => Build(r.ToOrgRow(), childrenOf, new HashSet<int>()))
                .ToList();
        }
        else
        {
            method = "tree";
            var all = await db.Contacts.AsNoTracking()
                .OrderBy(c => c.FirstName).ThenBy(c => c.LastName)
                .Select(c => new OrgRow(
                    c.Id,
                    c.FirstName + " " + c.LastName,
                    c.ManagerId,
                    c.Role == null ? null : c.Role.Name))
                .ToListAsync();

            var childrenOf = all
                .Where(p => p.ManagerId is not null)
                .GroupBy(p => p.ManagerId!.Value)
                .ToDictionary(g => g.Key, g => g.ToList());

            var byId = all.ToDictionary(p => p.Id);
            IEnumerable<OrgRow> rootRows = rootId is int id && byId.TryGetValue(id, out var picked)
                ? new[] { picked }
                : all.Where(p => p.ManagerId is null);

            roots = rootRows
                .Select(r => Build(r, childrenOf, new HashSet<int>()))
                .ToList();
        }

        sw.Stop();
        return View(new OrgChartViewModel(roots, people, rootId, method, sw.ElapsedMilliseconds));
    }

    // สร้างต้นไม้แบบ recursive; path กันวนลูปถ้าข้อมูลหัวหน้าวนกลับ
    private static OrgNode Build(OrgRow row, Dictionary<int, List<OrgRow>> childrenOf, HashSet<int> path)
    {
        path.Add(row.Id);
        var kids = new List<OrgNode>();
        if (childrenOf.TryGetValue(row.Id, out var list))
        {
            foreach (var child in list)
            {
                if (!path.Contains(child.Id))
                    kids.Add(Build(child, childrenOf, path));
            }
        }
        path.Remove(row.Id);
        return new OrgNode(row.Id, row.Name, row.RoleName, kids);
    }
}