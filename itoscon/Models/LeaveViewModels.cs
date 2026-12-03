using System.ComponentModel.DataAnnotations;
using itoscon.Services;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace itoscon.Models;

// ฟอร์มยื่นใบลา: มีเฉพาะช่องที่ผู้ใช้กรอกได้ (ไม่มี Status/ApproverId/ContactId → over-posting ไม่ได้)
// วันที่รับเป็นข้อความ yyyy-MM-dd แล้วแปลงเองด้วย InvariantCulture (ดู LeaveService.ParseDate)
public class LeaveFormViewModel
{
    [Display(Name = "leave.field.type")]
    [LRequired(ErrorMessage = "leave.err.typeRequired")]
    public int? LeaveTypeId { get; set; }

    [Display(Name = "leave.field.start")]
    [LRequired(ErrorMessage = "leave.err.startRequired")]
    public string? StartDate { get; set; }

    [Display(Name = "leave.field.end")]
    [LRequired(ErrorMessage = "leave.err.endRequired")]
    public string? EndDate { get; set; }

    [Display(Name = "leave.field.reason")]
    [LStringLength(500, ErrorMessage = "leave.err.reasonLength")]
    public string? Reason { get; set; }

    // สำหรับแสดงผลเท่านั้น: [BindNever] ไม่ให้ model binding รับค่าจากฟอร์ม (เติมจาก DB ทุกครั้ง)
    [BindNever] public List<LeaveType> Types { get; set; } = [];
    [BindNever] public List<LeaveBalance> Balances { get; set; } = [];
    [BindNever] public DateOnly EarliestStartDate { get; set; }
}

public class LeaveIndexViewModel
{
    public int Year { get; set; }
    public List<LeaveBalance> Balances { get; set; } = [];
    public List<LeaveRow> Requests { get; set; } = [];
    public bool IsManager { get; set; }
    public int PendingForMe { get; set; }
}

public class LeaveApprovalsViewModel
{
    public List<LeaveRow> Pending { get; set; } = [];
    public List<LeaveRow> Decided { get; set; } = [];
}

public class LeaveReportViewModel
{
    public int Year { get; set; }
    public DateOnly Today { get; set; }
    public LeaveViewScope Scope { get; set; }
    public List<DepartmentMonthRow> Monthly { get; set; } = [];
    public List<OnLeaveRow> OnLeave { get; set; } = [];
    public List<OnLeaveCount> OnLeaveCounts { get; set; } = [];
}
