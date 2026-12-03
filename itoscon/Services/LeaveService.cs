using System.Data;
using System.Globalization;
using itoscon.Data;
using itoscon.Models;
using Microsoft.EntityFrameworkCore;

namespace itoscon.Services;

// ---------- ชนิดข้อมูลที่ service รับ/คืน ----------

// ผลของการยื่น/อนุมัติ/ยกเลิก (Error = None แปลว่าสำเร็จ)
public enum LeaveError
{
    None,
    TypeNotFound,   // ประเภทการลาไม่มีอยู่จริง (ฟอร์มถูกแก้)
    InvalidRange,   // วันสิ้นสุดก่อนวันเริ่ม หรือวันที่อ่านไม่ออก
    BackdateTooFar, // วันเริ่มย้อนหลังเกิน MaxBackdateDays วัน
    CrossYear,      // ช่วงลาข้ามปี (สิทธิ์นับรายปี ให้แยกเป็น 2 ใบ)
    NoWorkingDays,  // ช่วงที่เลือกเป็นเสาร์–อาทิตย์ทั้งหมด
    Overlap,        // ทับกับใบลาเดิมที่ยังรออนุมัติหรืออนุมัติแล้ว
    OverBalance,    // เกินสิทธิ์คงเหลือของประเภทนั้นในปีนั้น
    NotFound,
    NotManager,     // ไม่ใช่หัวหน้าตรงของผู้ขอ
    NotOwner,       // ยกเลิกใบลาของคนอื่น
    NotPending,     // ใบลาถูกตัดสิน/ยกเลิกไปแล้ว
    Concurrency     // มีคนแก้ใบลานี้ระหว่างที่เราเปิดหน้าอยู่ (RowVersion ไม่ตรง)
}

public record LeaveResult(LeaveError Error, int? Id = null)
{
    public bool Ok => Error == LeaveError.None;
    public static readonly LeaveResult Success = new(LeaveError.None);
}

// สิ่งที่ผู้ใช้กรอกในฟอร์มยื่นใบลา (แยกจาก entity → ไม่มีทาง over-post Status/ApproverId)
public record LeaveInput(int LeaveTypeId, DateOnly StartDate, DateOnly EndDate, string? Reason);

// สิทธิ์ลาของฉันต่อประเภท ในปีที่เลือก
public record LeaveBalance(int LeaveTypeId, string Code, int Entitled, int Approved, int Pending)
{
    // วันที่ยังยื่นได้ = สิทธิ์ − (อนุมัติแล้ว + รออนุมัติ)
    public int Remaining => Entitled - Approved - Pending;
}

// 1 แถวในรายการใบลา (ของฉัน / กล่องอนุมัติ)
public record LeaveRow(
    int Id,
    string RequesterName,
    string? Department,
    string TypeCode,
    DateOnly StartDate,
    DateOnly EndDate,
    int WorkingDays,
    string Reason,
    LeaveStatus Status,
    string? ApproverName,
    DateTime CreatedAt,
    byte[] RowVersion,
    bool RequesterHasNoManager); // true = ใบลานี้มาถึง Admin เพราะผู้ขอไม่มีหัวหน้า

// รายงาน: จำนวนวันลา (อนุมัติแล้ว) ของแผนกหนึ่งในเดือนหนึ่ง
public record DepartmentMonthRow(string? Department, int Month, int Requests, int Days);

// รายงาน: ใครลาวันนี้
public record OnLeaveRow(string Name, string? Department, string TypeCode, DateOnly StartDate, DateOnly EndDate);
public record OnLeaveCount(string? Department, int People);

// คนที่ดูรายงาน "ใครลาวันนี้" เห็นใบลาของใครได้บ้าง
public enum LeaveViewScope
{
    Self,     // พนักงานทั่วไป: เฉพาะของตัวเอง
    Team,     // หัวหน้า: ตัวเอง + ลูกน้องตรง
    Everyone  // Admin: ทุกคน
}

// ---------- (C.2–C.5) ระบบการลา ----------
public class LeaveService(AppDbContext db, TimeProvider time)
{
    public const int MinYear = 2000, MaxYear = 2100;

    // ลาย้อนหลังได้ไม่เกินกี่วัน (นับจากวันนี้ตามเวลาไทย) เช่น ป่วยแล้วมายื่นทีหลัง
    public const int MaxBackdateDays = 30;

    // วันที่ที่แสดงในหน้าเว็บเป็น ค.ศ. เสมอ (InvariantCulture) — ถ้าใช้ culture th-TH จะได้ พ.ศ.
    public static string FormatDate(DateOnly date) => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    // วันแรกที่ยังยื่นย้อนหลังได้ (ใช้ทั้งตรวจฝั่ง server และตั้ง min ของช่องวันที่)
    public DateOnly EarliestStartDate() => Today().AddDays(-MaxBackdateDays);

    // วันนี้ตามเวลาไทย (server ใน Docker เป็น UTC — ตี 1 เวลาไทยยังเป็นเมื่อวานใน UTC)
    public DateOnly Today() => DateOnly.FromDateTime(DisplayTime.ToLocal(time.GetUtcNow().UtcDateTime));

    // นับวันทำงาน (จันทร์–ศุกร์) รวมวันแรกและวันสุดท้าย
    // หมายเหตุ: ยังไม่มีตารางวันหยุดนักขัตฤกษ์ ถ้าเพิ่มภายหลังให้ตัดวันในตารางนั้นออกที่นี่ที่เดียว
    public static int CountWorkingDays(DateOnly start, DateOnly end)
    {
        var days = 0;
        for (var d = start; d <= end; d = d.AddDays(1))
        {
            if (d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)) days++;
        }
        return days;
    }

    // อ่านวันที่จาก <input type="date"> ซึ่งส่งมาเป็น yyyy-MM-dd เสมอ
    // ใช้ InvariantCulture เพราะ th-TH ใช้ปฏิทินพุทธศักราช: 2026 จะถูกตีความเป็น พ.ศ. 2026 (= ค.ศ. 1483)
    public static DateOnly? ParseDate(string? value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d : null;

    public Task<List<LeaveType>> GetTypesAsync() =>
        db.LeaveTypes.AsNoTracking().OrderBy(t => t.Id).ToListAsync();

    // ---------- (C.5) วันลาคงเหลือของฉัน ----------
    // GroupBy ตามประเภทบน SQL Server: ได้ผลรวมวันที่อนุมัติแล้ว/รออนุมัติแยกกันใน query เดียว
    public async Task<List<LeaveBalance>> GetBalancesAsync(int contactId, int year)
    {
        var (from, to) = YearRange(year);

        var used = await db.LeaveRequests.AsNoTracking()
            .Where(r => r.ContactId == contactId
                        && (r.Status == LeaveStatus.Pending || r.Status == LeaveStatus.Approved)
                        && r.StartDate >= from && r.StartDate <= to)
            .GroupBy(r => r.LeaveTypeId)
            .Select(g => new
            {
                LeaveTypeId = g.Key,
                Approved = g.Sum(r => r.Status == LeaveStatus.Approved ? r.WorkingDays : 0),
                Pending = g.Sum(r => r.Status == LeaveStatus.Pending ? r.WorkingDays : 0)
            })
            .ToDictionaryAsync(x => x.LeaveTypeId);

        // ประเภทการลามีแค่ไม่กี่แถว รวมกับผลรวมในหน่วยความจำได้ (ไม่ใช่การดึงใบลาทั้งตารางมาคำนวณ)
        var types = await GetTypesAsync();
        return types.Select(t => used.TryGetValue(t.Id, out var u)
                ? new LeaveBalance(t.Id, t.Code, t.DaysPerYear, u.Approved, u.Pending)
                : new LeaveBalance(t.Id, t.Code, t.DaysPerYear, 0, 0))
            .ToList();
    }

    // ---------- (C.2) ยื่นใบลา ----------
    public async Task<LeaveResult> SubmitAsync(int contactId, LeaveInput input)
    {
        // ปีที่ยอมรับ: กันค่าสุดขั้วจากฟอร์มที่ถูกแก้ (เช่น 9999-12-31 ทำให้ AddDays ล้นแล้วเกิด error 500)
        if (input.StartDate.Year is < MinYear or > MaxYear || input.EndDate.Year is < MinYear or > MaxYear)
            return new(LeaveError.InvalidRange);
        if (input.EndDate < input.StartDate) return new(LeaveError.InvalidRange);
        if (input.StartDate < EarliestStartDate()) return new(LeaveError.BackdateTooFar);
        if (input.StartDate.Year != input.EndDate.Year) return new(LeaveError.CrossYear);

        var workingDays = CountWorkingDays(input.StartDate, input.EndDate);
        if (workingDays == 0) return new(LeaveError.NoWorkingDays);

        var type = await db.LeaveTypes.AsNoTracking().FirstOrDefaultAsync(t => t.Id == input.LeaveTypeId);
        if (type is null) return new(LeaveError.TypeNotFound);

        var (yearStart, yearEnd) = YearRange(input.StartDate.Year);

        // เช็ก "ไม่ทับ" + "ไม่เกินสิทธิ์" แล้ว INSERT ต้องเป็นก้อนเดียวกัน
        // ถ้าผู้ใช้กดส่ง 2 แท็บพร้อมกัน ทั้งสอง request อาจเช็กผ่านก่อนที่อีกฝั่งจะ INSERT
        // → ใช้ transaction ระดับ Serializable: SQL Server ล็อกช่วงของ index (ContactId, Status, StartDate) ที่เราอ่าน
        //   request ที่สองต้องรอ หรือถูกเลือกเป็น deadlock victim (error 1205) แล้ว EnableRetryOnFailure ลองใหม่
        //   รอบใหม่จะเห็นใบลาของ request แรกแล้วตอบ Overlap
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear(); // ถ้า retry รอบใหม่ เริ่มจากศูนย์
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);

            // ช่วง [A, B] กับ [C, D] ทับกันเมื่อ A <= D และ C <= B
            var overlaps = await db.LeaveRequests.AnyAsync(r =>
                r.ContactId == contactId
                && (r.Status == LeaveStatus.Pending || r.Status == LeaveStatus.Approved)
                && r.StartDate <= input.EndDate
                && r.EndDate >= input.StartDate);
            if (overlaps) return new LeaveResult(LeaveError.Overlap);

            // SUM บน SQL Server (int? เพราะถ้าไม่มีแถวเลย SUM ได้ NULL)
            var used = await db.LeaveRequests
                .Where(r => r.ContactId == contactId
                            && r.LeaveTypeId == type.Id
                            && (r.Status == LeaveStatus.Pending || r.Status == LeaveStatus.Approved)
                            && r.StartDate >= yearStart && r.StartDate <= yearEnd)
                .SumAsync(r => (int?)r.WorkingDays) ?? 0;
            if (used + workingDays > type.DaysPerYear) return new LeaveResult(LeaveError.OverBalance);

            var request = new LeaveRequest
            {
                ContactId = contactId,
                LeaveTypeId = type.Id,
                StartDate = input.StartDate,
                EndDate = input.EndDate,
                WorkingDays = workingDays,
                Reason = (input.Reason ?? string.Empty).Trim(),
                Status = LeaveStatus.Pending
            };
            db.LeaveRequests.Add(request);
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return new LeaveResult(LeaveError.None, request.Id);
        });
    }

    // ---------- รายการใบลาของฉัน ----------
    public Task<List<LeaveRow>> GetMineAsync(int contactId, int year)
    {
        var (from, to) = YearRange(year);
        return ProjectRows(db.LeaveRequests.AsNoTracking()
                .Where(r => r.ContactId == contactId && r.StartDate >= from && r.StartDate <= to)
                .OrderByDescending(r => r.StartDate).ThenByDescending(r => r.Id))
            .ToListAsync();
    }

    // ---------- (C.3) กล่องใบลารออนุมัติ ----------
    // ใครอนุมัติใบลาได้ (กฎเดียวกับ DecideAsync):
    //   1. หัวหน้าตรงของผู้ขอ (Requester.ManagerId = ฉัน)
    //   2. ผู้ขอไม่มีหัวหน้า (CEO / หัวหน้าถูกลบ) → Admin คนไหนก็ได้ ยกเว้นตัวผู้ขอเอง
    // ทั้งหมดกรองใน SQL (JOIN) ไม่ได้ดึงทุกใบมากรองใน C#
    public async Task<List<LeaveRow>> GetInboxAsync(int approverId)
    {
        var isAdmin = await IsAdminAsync(approverId);
        return await ProjectRows(PendingFor(approverId, isAdmin)
                .AsNoTracking()
                .OrderBy(r => r.StartDate).ThenBy(r => r.Id))
            .ToListAsync();
    }

    // ใบลาที่หัวหน้าตัดสินไปแล้วล่าสุด (ให้เห็นว่ากดอะไรไป)
    public Task<List<LeaveRow>> GetDecidedByAsync(int managerId, int take = 20) =>
        ProjectRows(db.LeaveRequests.AsNoTracking()
                .Where(r => r.ApproverId == managerId)
                .OrderByDescending(r => r.DecidedAt).ThenByDescending(r => r.Id)
                .Take(take))
            .ToListAsync();

    // มีหน้าที่อนุมัติใบลาไหม: มีลูกน้อง หรือเป็น Admin (รับใบลาของคนที่ไม่มีหัวหน้า)
    public async Task<bool> CanApproveAsync(int approverId) =>
        await db.Contacts.AnyAsync(c => c.ManagerId == approverId) || await IsAdminAsync(approverId);

    public async Task<int> CountPendingForAsync(int approverId) =>
        await PendingFor(approverId, await IsAdminAsync(approverId)).CountAsync();

    // สิทธิ์ Admin อ่านจาก DB ไม่ใช่จาก cookie: ถ้าถูกถอด Admin ระหว่างที่ยัง login อยู่ จะอนุมัติไม่ได้ทันที
    public Task<bool> IsAdminAsync(int contactId) =>
        db.Contacts.AnyAsync(c => c.Id == contactId && c.IsAdmin);

    // ใบลาที่รอ "ฉัน" อนุมัติ (ใช้ทั้งกล่องอนุมัติและตัวนับ)
    private IQueryable<LeaveRequest> PendingFor(int approverId, bool isAdmin) =>
        db.LeaveRequests.Where(r => r.Status == LeaveStatus.Pending
            && (r.Requester.ManagerId == approverId
                || (isAdmin && r.Requester.ManagerId == null && r.ContactId != approverId)));

    // ---------- (C.3 + C.4) อนุมัติ / ปฏิเสธ ----------
    // rowVersion = ค่าที่หน้ากล่องอนุมัติได้ไปตอนเปิด (ซ่อนอยู่ในฟอร์ม)
    public Task<LeaveResult> ApproveAsync(int managerId, int requestId, byte[] rowVersion) =>
        DecideAsync(managerId, requestId, rowVersion, LeaveStatus.Approved);

    public Task<LeaveResult> RejectAsync(int managerId, int requestId, byte[] rowVersion) =>
        DecideAsync(managerId, requestId, rowVersion, LeaveStatus.Rejected);

    private async Task<LeaveResult> DecideAsync(int managerId, int requestId, byte[] rowVersion, LeaveStatus decision)
    {
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync();

            var request = await db.LeaveRequests.FirstOrDefaultAsync(r => r.Id == requestId);
            if (request is null) return new LeaveResult(LeaveError.NotFound);

            // (C.3) ตรวจฝั่ง server ทุกครั้ง: ซ่อนปุ่มในหน้าเว็บอย่างเดียวไม่พอ (ยิง POST ตรงได้)
            // อ่านหัวหน้าของผู้ขอ "ตอนนี้" จาก DB ไม่เชื่อค่าจากฟอร์ม
            var requesterManagerId = await db.Contacts
                .Where(c => c.Id == request.ContactId)
                .Select(c => c.ManagerId)
                .FirstOrDefaultAsync();
            var allowed = requesterManagerId == managerId
                          // ผู้ขอไม่มีหัวหน้า → Admin อนุมัติแทน แต่อนุมัติใบลาของตัวเองไม่ได้
                          || (requesterManagerId == null && request.ContactId != managerId && await IsAdminAsync(managerId));
            if (!allowed) return new LeaveResult(LeaveError.NotManager);

            if (request.Status != LeaveStatus.Pending) return new LeaveResult(LeaveError.NotPending);

            // (C.4) ให้ EF ใส่ WHERE RowVersion = <ค่าที่หน้าเว็บได้ไป> ใน UPDATE
            // ถ้ามีคนแก้ใบนี้ไปแล้ว (อีกแท็บกดไปก่อน / ผู้ขอยกเลิก) จะ UPDATE ได้ 0 แถว → DbUpdateConcurrencyException
            db.Entry(request).Property(r => r.RowVersion).OriginalValue = rowVersion;
            request.Status = decision;
            request.ApproverId = managerId;
            request.DecidedAt = time.GetUtcNow().UtcDateTime;

            try
            {
                await db.SaveChangesAsync();
            }
            catch (DbUpdateConcurrencyException)
            {
                return new LeaveResult(LeaveError.Concurrency); // tx ถูก rollback ตอน dispose
            }

            await tx.CommitAsync();
            return LeaveResult.Success;
        });
    }

    // ---------- ผู้ขอยกเลิกใบลาของตัวเอง (เฉพาะที่ยังรออนุมัติ) ----------
    public async Task<LeaveResult> CancelAsync(int contactId, int requestId, byte[] rowVersion)
    {
        var request = await db.LeaveRequests.FirstOrDefaultAsync(r => r.Id == requestId);
        if (request is null) return new(LeaveError.NotFound);
        if (request.ContactId != contactId) return new(LeaveError.NotOwner);
        if (request.Status != LeaveStatus.Pending) return new(LeaveError.NotPending);

        db.Entry(request).Property(r => r.RowVersion).OriginalValue = rowVersion;
        request.Status = LeaveStatus.Cancelled;
        try
        {
            await db.SaveChangesAsync();
            return LeaveResult.Success;
        }
        catch (DbUpdateConcurrencyException)
        {
            return new(LeaveError.Concurrency); // หัวหน้าเพิ่งอนุมัติ/ปฏิเสธไปพอดี
        }
    }

    // ---------- (C.5) รายงาน ----------

    // วันลาที่อนุมัติแล้วต่อแผนกต่อเดือน — GroupBy (แผนก, เดือน) บน SQL Server
    // ใบลาที่คร่อมสองเดือนนับเข้าเดือนของวันเริ่ม (ดูหมายเหตุใน docs/pr/capstone-leave.md)
    public Task<List<DepartmentMonthRow>> GetDepartmentMonthlyAsync(int year)
    {
        var (from, to) = YearRange(year);
        return db.LeaveRequests.AsNoTracking()
            .Where(r => r.Status == LeaveStatus.Approved && r.StartDate >= from && r.StartDate <= to)
            .GroupBy(r => new
            {
                Department = r.Requester.Team == null ? null : r.Requester.Team.Department.Name,
                r.StartDate.Month
            })
            // เรียงก่อน Select: EF แปล OrderBy บน record ที่สร้างด้วย constructor เป็น SQL ไม่ได้
            .OrderBy(g => g.Key.Department == null).ThenBy(g => g.Key.Department).ThenBy(g => g.Key.Month)
            .Select(g => new DepartmentMonthRow(g.Key.Department, g.Key.Month, g.Count(), g.Sum(r => r.WorkingDays)))
            .ToListAsync();
    }

    // สิทธิ์ดู "ใครลาวันนี้": Admin เห็นทุกคน, หัวหน้าเห็นตัวเอง + ลูกน้องตรง, คนทั่วไปเห็นของตัวเอง
    // อ่าน IsAdmin / ลูกน้อง จาก DB ไม่ใช่จาก cookie
    public async Task<LeaveViewScope> GetViewScopeAsync(int viewerId) =>
        await IsAdminAsync(viewerId) ? LeaveViewScope.Everyone
        : await db.Contacts.AnyAsync(c => c.ManagerId == viewerId) ? LeaveViewScope.Team
        : LeaveViewScope.Self;

    // ใบลาที่อนุมัติแล้วและครอบวันที่ day เฉพาะคนที่ viewer มีสิทธิ์เห็น — กรองใน SQL
    private IQueryable<LeaveRequest> OnLeave(DateOnly day, int viewerId, LeaveViewScope scope) =>
        db.LeaveRequests.AsNoTracking()
            .Where(r => r.Status == LeaveStatus.Approved && r.StartDate <= day && r.EndDate >= day)
            .Where(r => scope == LeaveViewScope.Everyone
                        || r.ContactId == viewerId
                        || (scope == LeaveViewScope.Team && r.Requester.ManagerId == viewerId));

    // ใครลาวันนี้ (อนุมัติแล้ว และวันนี้อยู่ในช่วงลา)
    public Task<List<OnLeaveRow>> GetOnLeaveAsync(DateOnly day, int viewerId, LeaveViewScope scope) =>
        OnLeave(day, viewerId, scope)
            .OrderBy(r => r.Requester.Team == null)
            .ThenBy(r => r.Requester.Team!.Department.Name)
            .ThenBy(r => r.Requester.FirstName).ThenBy(r => r.Requester.LastName)
            .Select(r => new OnLeaveRow(
                r.Requester.FirstName + " " + r.Requester.LastName,
                r.Requester.Team == null ? null : r.Requester.Team.Department.Name,
                r.LeaveType.Code,
                r.StartDate,
                r.EndDate))
            .ToListAsync();

    // จำนวนคนที่ลาวันนี้ต่อแผนก — GroupBy บน SQL Server
    public Task<List<OnLeaveCount>> CountOnLeaveByDepartmentAsync(DateOnly day, int viewerId, LeaveViewScope scope) =>
        OnLeave(day, viewerId, scope)
            .GroupBy(r => r.Requester.Team == null ? null : r.Requester.Team.Department.Name)
            .OrderBy(g => g.Key == null).ThenBy(g => g.Key)
            .Select(g => new OnLeaveCount(g.Key, g.Select(r => r.ContactId).Distinct().Count()))
            .ToListAsync();

    // ---------- ตัวช่วย ----------

    private static (DateOnly From, DateOnly To) YearRange(int year) => (new DateOnly(year, 1, 1), new DateOnly(year, 12, 31));

    // projection เดียวใช้ทั้งหน้า "ของฉัน", กล่องอนุมัติ และประวัติการตัดสิน
    // Select เฉพาะคอลัมน์ที่ใช้ → EF JOIN ตารางที่เกี่ยวข้องใน query เดียว (ไม่มี N+1)
    private static IQueryable<LeaveRow> ProjectRows(IQueryable<LeaveRequest> query) =>
        query.Select(r => new LeaveRow(
            r.Id,
            r.Requester.FirstName + " " + r.Requester.LastName,
            r.Requester.Team == null ? null : r.Requester.Team.Department.Name,
            r.LeaveType.Code,
            r.StartDate,
            r.EndDate,
            r.WorkingDays,
            r.Reason,
            r.Status,
            r.Approver == null ? null : r.Approver.FirstName + " " + r.Approver.LastName,
            r.CreatedAt,
            r.RowVersion,
            r.Requester.ManagerId == null));
}
