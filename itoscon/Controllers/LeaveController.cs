using itoscon.Models;
using itoscon.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace itoscon.Controllers;

// (capstone) ระบบการลา — งานจริงอยู่ใน LeaveService, controller ดูแลแค่ HTTP
// ผู้ใช้ปัจจุบันมาจาก cookie (claim NameIdentifier) เสมอ ไม่รับ id ของ "ตัวเอง" จากฟอร์ม
[Authorize]
public class LeaveController(LeaveService leaves, IStaticText t) : Controller
{
    // GET: /Leave?year=2026  สิทธิ์คงเหลือ + ใบลาของฉัน
    public async Task<IActionResult> Index(int? year)
    {
        if (User.UserId() is not int me) return Challenge();
        var y = ValidYear(year) ?? leaves.Today().Year;

        var isManager = await leaves.CanApproveAsync(me); // มีลูกน้อง หรือเป็น Admin
        return View(new LeaveIndexViewModel
        {
            Year = y,
            Balances = await leaves.GetBalancesAsync(me, y),
            Requests = await leaves.GetMineAsync(me, y),
            IsManager = isManager,
            PendingForMe = isManager ? await leaves.CountPendingForAsync(me) : 0
        });
    }

    // GET: /Leave/Create
    public async Task<IActionResult> Create()
    {
        if (User.UserId() is not int me) return Challenge();
        var today = leaves.Today().ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var vm = new LeaveFormViewModel { StartDate = today, EndDate = today };
        await FillFormAsync(vm, me);
        return View(vm);
    }

    // POST: /Leave/Create
    // [Bind] ไม่จำเป็นเพราะ view model มีแค่ช่องที่อนุญาต; Types/Balances เติมใหม่ทุกครั้งจาก DB
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(LeaveFormViewModel vm)
    {
        if (User.UserId() is not int me) return Challenge();

        var start = LeaveService.ParseDate(vm.StartDate);
        var end = LeaveService.ParseDate(vm.EndDate);
        if (vm.StartDate is not null && start is null)
            ModelState.AddModelError(nameof(vm.StartDate), t["leave.err.dateFormat"]);
        if (vm.EndDate is not null && end is null)
            ModelState.AddModelError(nameof(vm.EndDate), t["leave.err.dateFormat"]);

        if (ModelState.IsValid)
        {
            var result = await leaves.SubmitAsync(me, new LeaveInput(vm.LeaveTypeId!.Value, start!.Value, end!.Value, vm.Reason));
            if (result.Ok)
            {
                TempData["Message"] = t["leave.msg.submitted"];
                return RedirectToAction(nameof(Index), new { year = start.Value.Year });
            }
            AddError(result.Error);
        }

        await FillFormAsync(vm, me);
        return View(vm);
    }

    // POST: /Leave/Cancel/5  ผู้ขอยกเลิกใบลาที่ยังรออนุมัติ
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancel(int id, byte[] rowVersion, int? year)
    {
        if (User.UserId() is not int me) return Challenge();
        var result = await leaves.CancelAsync(me, id, rowVersion);
        if (result.Error is LeaveError.NotOwner or LeaveError.NotFound) return NotFound();

        Flash(result, "leave.msg.cancelled");
        return RedirectToAction(nameof(Index), new { year });
    }

    // GET: /Leave/Approvals  กล่องใบลารออนุมัติ: ของลูกน้องตรง + (ถ้าเป็น Admin) ของคนที่ไม่มีหัวหน้า
    // ใครก็เปิดได้ แต่จะเห็นเฉพาะใบลาที่ตัวเองมีสิทธิ์อนุมัติ (ไม่มี = ว่าง)
    public async Task<IActionResult> Approvals()
    {
        if (User.UserId() is not int me) return Challenge();
        return View(new LeaveApprovalsViewModel
        {
            Pending = await leaves.GetInboxAsync(me),
            Decided = await leaves.GetDecidedByAsync(me)
        });
    }

    // POST: /Leave/Approve/5
    [HttpPost]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Approve(int id, byte[] rowVersion) =>
        DecideAsync(me => leaves.ApproveAsync(me, id, rowVersion), "leave.msg.approved");

    // POST: /Leave/Reject/5
    [HttpPost]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Reject(int id, byte[] rowVersion) =>
        DecideAsync(me => leaves.RejectAsync(me, id, rowVersion), "leave.msg.rejected");

    // GET: /Leave/Report?year=2026  วันลาต่อแผนกต่อเดือน + ใครลาวันนี้
    public async Task<IActionResult> Report(int? year)
    {
        if (User.UserId() is not int me) return Challenge();
        var today = leaves.Today();
        var scope = await leaves.GetViewScopeAsync(me);
        var y = ValidYear(year) ?? today.Year;
        return View(new LeaveReportViewModel
        {
            Year = y,
            Today = today,
            Monthly = await leaves.GetDepartmentMonthlyAsync(y),
            Scope = scope,
            OnLeave = await leaves.GetOnLeaveAsync(today, me, scope),
            OnLeaveCounts = await leaves.CountOnLeaveByDepartmentAsync(today, me, scope)
        });
    }

    // ---------- ตัวช่วย ----------

    private async Task<IActionResult> DecideAsync(Func<int, Task<LeaveResult>> decide, string successKey)
    {
        if (User.UserId() is not int me) return Challenge();
        var result = await decide(me);

        // (C.3) ไม่ใช่หัวหน้าตรงของผู้ขอ (และไม่ใช่กรณี Admin รับแทน) → 403 ไม่บอกรายละเอียดใบลาของคนอื่น
        if (result.Error == LeaveError.NotManager) return Forbid();
        if (result.Error == LeaveError.NotFound) return NotFound();

        Flash(result, successKey);
        return RedirectToAction(nameof(Approvals));
    }

    private void Flash(LeaveResult result, string successKey)
    {
        if (result.Ok) TempData["Message"] = t[successKey];
        else TempData["Error"] = t[ErrorKey(result.Error)];
    }

    private async Task FillFormAsync(LeaveFormViewModel vm, int me)
    {
        var year = LeaveService.ParseDate(vm.StartDate)?.Year ?? leaves.Today().Year;
        vm.Types = await leaves.GetTypesAsync();
        vm.EarliestStartDate = leaves.EarliestStartDate();
        vm.Balances = await leaves.GetBalancesAsync(me, year);
    }

    // ผูกข้อผิดพลาดกับช่องที่เกี่ยวข้อง ให้ข้อความไปขึ้นใต้ช่องนั้นในฟอร์ม
    private void AddError(LeaveError error)
    {
        var field = error switch
        {
            LeaveError.TypeNotFound or LeaveError.OverBalance => nameof(LeaveFormViewModel.LeaveTypeId),
            LeaveError.InvalidRange or LeaveError.CrossYear or LeaveError.NoWorkingDays => nameof(LeaveFormViewModel.EndDate),
            LeaveError.Overlap or LeaveError.BackdateTooFar => nameof(LeaveFormViewModel.StartDate),
            _ => string.Empty // ข้อความรวมด้านบนฟอร์ม
        };
        ModelState.AddModelError(field, t[ErrorKey(error)]);
    }

    private static string ErrorKey(LeaveError error) => error switch
    {
        LeaveError.TypeNotFound => "leave.err.typeNotFound",
        LeaveError.InvalidRange => "leave.err.invalidRange",
        LeaveError.BackdateTooFar => "leave.err.backdate",
        LeaveError.CrossYear => "leave.err.crossYear",
        LeaveError.NoWorkingDays => "leave.err.noWorkingDays",
        LeaveError.Overlap => "leave.err.overlap",
        LeaveError.OverBalance => "leave.err.overBalance",
        LeaveError.NotPending => "leave.err.notPending",
        LeaveError.Concurrency => "leave.err.concurrency",
        _ => "leave.err.generic"
    };

    private static int? ValidYear(int? year) => year is >= LeaveService.MinYear and <= LeaveService.MaxYear ? year : null;
}
