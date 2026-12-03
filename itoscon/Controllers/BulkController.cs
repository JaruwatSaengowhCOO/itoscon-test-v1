using itoscon.Data;
using itoscon.Models;
using itoscon.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace itoscon.Controllers;

// (3.5) แก้ข้อมูลทีละหลายแถวด้วยคำสั่งเดียว (ExecuteUpdateAsync / ExecuteDeleteAsync)
// ไม่โหลด entity เข้ามาในหน่วยความจำ → ไม่ผ่าน ChangeTracker และไม่ผ่าน SaveChanges
// ดังนั้นสิ่งที่ SaveChanges เคยทำให้ (UpdatedAt, ประวัติเงินเดือน) ต้องทำเองในคำสั่งนั้น
// (4.1) เฉพาะ Admin: จัดการโครงสร้างองค์กร/ตำแหน่ง และงานที่แก้ข้อมูลหลายคนพร้อมกัน
[Authorize(Policy = Policies.Admin)]
public class BulkController(AppDbContext db, IStaticText t, ICurrentUser currentUser) : Controller
{
    private const decimal MaxSalary = 1_000_000_000m; // ตรงกับ [LRange] ของ Contact.Salary

    // GET: /Bulk
    public async Task<IActionResult> Index()
    {
        // จำนวนคนต่อทีม/แผนก นับใน SQL (subquery COUNT) ใน query เดียวต่อรายการ
        var teams = await db.Teams.AsNoTracking()
            .OrderBy(tm => tm.Department.Division.Name).ThenBy(tm => tm.Department.Name).ThenBy(tm => tm.Name)
            .Select(tm => new
            {
                tm.Id,
                Label = tm.Department.Division.Name + " / " + tm.Department.Name + " / " + tm.Name,
                Count = db.Contacts.Count(c => c.TeamId == tm.Id)
            })
            .ToListAsync();

        var departments = await db.Departments.AsNoTracking()
            .OrderBy(d => d.Division.Name).ThenBy(d => d.Name)
            .Select(d => new
            {
                d.Id,
                Label = d.Division.Name + " / " + d.Name,
                Count = db.Contacts.Count(c => c.Team != null && c.Team.DepartmentId == d.Id && c.Salary != null)
            })
            .ToListAsync();

        var people = t["bulk.peopleCount"];
        ViewData["Teams"] = teams
            .Select(x => new SelectListItem($"{x.Label} ({string.Format(people, x.Count)})", x.Id.ToString()))
            .ToList();
        ViewData["Departments"] = departments
            .Select(x => new SelectListItem($"{x.Label} ({string.Format(people, x.Count)})", x.Id.ToString()))
            .ToList();
        return View();
    }

    // POST: /Bulk/MoveTeam — ย้ายทุกคนในทีมต้นทางไปทีมปลายทาง (และลบทีมต้นทางถ้าเลือก)
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MoveTeam(int fromTeamId, int toTeamId, bool deleteSourceTeam, bool confirm)
    {
        if (!confirm) return Fail(t["bulk.err.confirm"]);
        if (fromTeamId == toTeamId) return Fail(t["bulk.err.sameTeam"]);

        var names = await db.Teams.AsNoTracking()
            .Where(tm => tm.Id == fromTeamId || tm.Id == toTeamId)
            .Select(tm => new { tm.Id, tm.Name })
            .ToListAsync();
        var from = names.FirstOrDefault(x => x.Id == fromTeamId);
        var to = names.FirstOrDefault(x => x.Id == toTeamId);
        if (from is null || to is null) return Fail(t["err.teamNotFound"]);

        var moved = 0;
        var now = DateTime.UtcNow;

        // EnableRetryOnFailure (Program.cs) ไม่ยอมให้เปิด transaction เองตรง ๆ
        // ต้องห่อด้วย execution strategy: ถ้าเน็ตสะดุด จะรันทั้งก้อน (รวม transaction) ใหม่ตั้งแต่ต้น
        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync();

            // UPDATE Contacts SET TeamId = @to, UpdatedAt = @now WHERE TeamId = @from AND IsDeleted = 0
            moved = await db.Contacts
                .Where(c => c.TeamId == fromTeamId)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(c => c.TeamId, (int?)toTeamId)
                    .SetProperty(c => c.UpdatedAt, now));

            if (deleteSourceTeam)
            {
                // DELETE FROM Teams WHERE Id = @from
                // คนที่ถูก soft delete ที่ยังอยู่ทีมนี้ FK เป็น SET NULL ฝั่ง DB จะปลดให้เอง
                await db.Teams.Where(tm => tm.Id == fromTeamId).ExecuteDeleteAsync();
            }

            // ถ้ามี exception ก่อนบรรทัดนี้ tx ถูก dispose โดยไม่ commit = rollback ทั้งหมด
            await tx.CommitAsync();
        });

        var msg = string.Format(t["bulk.msg.moved"], moved, from.Name, to.Name);
        if (deleteSourceTeam) msg += " " + string.Format(t["bulk.msg.teamDeleted"], from.Name);
        return Done(msg);
    }

    // POST: /Bulk/AdjustSalary — ปรับเงินเดือนทุกคนในแผนก x% + เก็บประวัติ ใน transaction เดียว
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AdjustSalary(int departmentId, decimal percent, bool confirm)
    {
        if (!confirm) return Fail(t["bulk.err.confirm"]);
        if (percent == 0 || percent < -50 || percent > 100) return Fail(t["bulk.err.percent"]);
        percent = Math.Round(percent, 2);

        var department = await db.Departments.AsNoTracking()
            .Where(d => d.Id == departmentId)
            .Select(d => d.Name)
            .FirstOrDefaultAsync();
        if (department is null) return Fail(t["err.departmentNotFound"]);

        var factor = 1 + percent / 100m;

        // คนที่จะถูกปรับ: ยังไม่ถูกลบ (query filter) อยู่ในทีมของแผนกนี้ และมีเงินเดือน
        var targets = db.Contacts.Where(c => c.Team != null && c.Team.DepartmentId == departmentId && c.Salary != null);

        // กันเงินเดือนเกินเพดานก่อนเริ่ม (ไม่งั้นจะได้ค่าที่ฟอร์มแก้ไขไม่ยอมรับ)
        if (await targets.AnyAsync(c => c.Salary!.Value * factor > MaxSalary))
            return Fail(t["bulk.err.overMax"]);

        var updated = 0;
        var now = DateTime.UtcNow;
        var changedBy = currentUser.Name;

        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync();

            // 1) เก็บประวัติก่อน (ต้องอ่านเงินเดือนเดิมก่อนถูก UPDATE)
            //    EF ไม่มี INSERT ... SELECT แบบ LINQ จึงใช้ SQL ดิบ (แบบ interpolated = เป็นพารามิเตอร์ทั้งหมด ไม่เสี่ยง SQL injection)
            //    SQL ดิบไม่ได้ query filter ต้องเขียน IsDeleted = 0 เอง และใช้ ROUND แบบเดียวกับข้อ 2 ค่าจะได้ตรงกัน
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO SalaryHistories (ContactId, OldSalary, NewSalary, Source, [Percent], ChangedBy, CreatedAt, UpdatedAt)
                SELECT c.Id, c.Salary, ROUND(c.Salary * {factor}, 2), {SalaryChangeSource.BulkAdjust}, {percent}, {changedBy}, {now}, {now}
                FROM Contacts AS c
                INNER JOIN Teams AS tm ON tm.Id = c.TeamId
                WHERE tm.DepartmentId = {departmentId} AND c.Salary IS NOT NULL AND c.IsDeleted = 0
                """);

            // 2) UPDATE ทุกคนในคำสั่งเดียว (Math.Round แปลเป็น ROUND(..., 2) ใน SQL)
            updated = await targets.ExecuteUpdateAsync(s => s
                .SetProperty(c => c.Salary, c => Math.Round(c.Salary!.Value * factor, 2))
                .SetProperty(c => c.UpdatedAt, now));

            await tx.CommitAsync();
        });

        return Done(string.Format(t["bulk.msg.adjusted"], updated, department, percent.ToString("+0.##;-0.##")));
    }

    private IActionResult Done(string message)
    {
        TempData["Message"] = message;
        return RedirectToAction(nameof(Index));
    }

    private IActionResult Fail(string message)
    {
        TempData["Error"] = message;
        return RedirectToAction(nameof(Index));
    }
}
