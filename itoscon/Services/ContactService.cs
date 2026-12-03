using System.Globalization;
using itoscon.Data;
using itoscon.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace itoscon.Services;

// ---------- ชนิดข้อมูลที่ service รับ/คืน (ไม่ผูกกับ MVC) ----------

// ตัวกรองของหน้ารายชื่อ/ส่งออก/API (Sort: name, lastName, team, salary)
public record ContactFilter(
    string? Search = null,
    int? DivisionId = null,
    int? DepartmentId = null,
    int? TeamId = null,
    int? RoleId = null,
    string Sort = "name",
    bool Desc = false);

public record ContactPage(List<ContactListItem> Items, int TotalCount, int Page, int PageSize)
{
    public int TotalPages => Math.Max(1, (int)Math.Ceiling(TotalCount / (double)PageSize));
}

// ข้อผิดพลาดที่ผูกกับช่องในฟอร์ม (MessageKey = key ใน th.json / en.json)
public record FieldError(string Field, string MessageKey);

public record IdName(int Id, string Name);

// ตัวเลือก dropdown ของฟอร์มเพิ่ม/แก้ไข
public record ContactLookups(
    List<IdName> Divisions,
    List<OrgOption> Departments,
    List<OrgOption> Teams,
    List<IdName> Roles,
    List<IdName> SubRoles,
    List<IdName> Managers,
    int? SelectedDivisionId,
    int? SelectedDepartmentId);

// ตัวเลือก dropdown ของตัวกรองหน้ารายชื่อ (ชื่อแสดงเป็น path ฝ่าย / แผนก / ทีม)
public record FilterLookups(List<IdName> Divisions, List<IdName> Departments, List<IdName> Teams, List<IdName> Roles);

public enum SaveStatus { Ok, NotFound, EmailTaken, Concurrency, Deleted, LastAdmin }

// (4.1/4.2) สิ่งที่ผู้แก้มีสิทธิ์เปลี่ยนในหน้าแก้ไข — ช่องที่ไม่มีสิทธิ์จะคงค่าเดิมใน DB ไม่ว่าฟอร์มส่งอะไรมา
public record EditPermissions(bool CanChangePassword, bool CanSetAdmin, bool CanChangeSalary, bool CanChangeManager);

// ผลการแก้ไข: กรณี Concurrency จะมีค่าล่าสุดใน DB (Latest) และชื่อของ Id ต่าง ๆ ไว้แสดง
public record UpdateResult(SaveStatus Status, Contact? Latest = null, ReferenceNames? LatestNames = null);
public record ReferenceNames(string? Team, string? Role, string? SubRole, string? Manager);

public record RestoreResult(SaveStatus Status, string Name = "", string Email = "");

// (4.6) query และการบันทึกทั้งหมดของพนักงาน แยกออกจาก controller
// ลงทะเบียนแบบ Scoped (อายุเท่ากับ DbContext = 1 request) ใน Program.cs
// controller เหลือแค่งานของ HTTP: รับค่า, ModelState, TempData, เลือก View
public class ContactService(AppDbContext db)
{
    private readonly PasswordHasher<Contact> _hasher = new();

    // ชื่อ unique index ของอีเมล (สร้างใน migration AddUniqueEmailIndex)
    public const string EmailIndex = "IX_Contacts_Email";

    // ================= รายชื่อ / ค้นหา =================

    // ================= (4.2) ขอบเขตการเห็นเงินเดือน =================

    // คนทั่วไป: ตัวเอง + ลูกน้องทั้งสาย ดึงด้วย recursive CTE ใน query เดียว
    public async Task<SalaryScope> GetSalaryScopeAsync(int? userId, bool isAdmin)
    {
        if (isAdmin) return SalaryScope.Everyone;
        if (userId is not int me) return SalaryScope.Nobody;

        // จำกัดความลึกที่ 99 ชั้น (ต่ำกว่า MAXRECURSION ค่าเริ่มต้น 100 ของ SQL Server)
        // และกันข้อมูลที่วนกันเองไม่ให้ query ค้าง
        var ids = await db.Database.SqlQuery<int>($"""
            WITH tree AS (
                SELECT c.Id, 0 AS Depth
                FROM Contacts AS c
                WHERE c.Id = {me} AND c.IsDeleted = 0
                UNION ALL
                SELECT c.Id, tree.Depth + 1
                FROM Contacts AS c
                INNER JOIN tree ON c.ManagerId = tree.Id
                WHERE c.IsDeleted = 0 AND tree.Depth < 99
            )
            SELECT DISTINCT Id AS Value FROM tree
            """).ToListAsync();

        return new SalaryScope(false, ids);
    }

    // ================= รายชื่อ / ค้นหา =================

    public async Task<ContactPage> GetPageAsync(ContactFilter filter, int page, int pageSize, SalaryScope scope)
    {
        var query = await FilterAsync(filter, scope);

        // จำนวนทั้งหมดก่อนแบ่งหน้า (COUNT ฝั่ง SQL)
        var total = await query.CountAsync();
        var totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
        page = Math.Clamp(page, 1, totalPages);

        var items = await Project(Order(query, filter, scope), scope)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        return new ContactPage(items, total, page, pageSize);
    }

    // (4.9) แถวเดียวในรูปแบบเดียวกับหน้ารายชื่อ (ใช้กับ GET /api/contacts/{id})
    public Task<ContactListItem?> GetListItemAsync(int id, SalaryScope scope) =>
        Project(db.Contacts.AsNoTracking().Where(c => c.Id == id), scope).FirstOrDefaultAsync();

    // (4.7) ทุกแถวตามตัวกรอง/การเรียงปัจจุบัน (ไม่แบ่งหน้า) สำหรับส่งออก CSV
    // จำกัดจำนวนกันไฟล์ใหญ่เกินจนเซิร์ฟเวอร์หน่วยความจำไม่พอ
    public const int MaxExportRows = 50_000;

    public async Task<List<ContactListItem>> GetForExportAsync(ContactFilter filter, SalaryScope scope)
    {
        var query = await FilterAsync(filter, scope);
        return await Project(Order(query, filter, scope), scope).Take(MaxExportRows).ToListAsync();
    }

    // ตัวกรองทุกตัวเป็น Where ที่ EF แปลเป็น SQL (ไม่ดึงข้อมูลมาคัดกรองใน C#)
    private async Task<IQueryable<Contact>> FilterAsync(ContactFilter f, SalaryScope scope)
    {
        var query = db.Contacts.AsNoTracking().AsQueryable();
        var all = scope.All;
        var visible = scope.VisibleIds;

        // ค้นหาหลายคำ: แต่ละคำต้องตรงกับอย่างน้อยหนึ่งช่อง
        if (!string.IsNullOrWhiteSpace(f.Search))
        {
            // รายการเงินเดือนที่ไม่ซ้ำกัน โหลดครั้งเดียวและโหลดเฉพาะเมื่อมีคำค้นที่เป็นตัวเลข
            List<decimal?>? salaryPool = null;

            foreach (var raw in f.Search.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                var term = raw; // คัดลอกค่าก่อนใช้ใน lambda

                // คำค้นเป็นตัวเลขหรือไม่ (ตัด , ออกก่อน เช่น 9,000 -> 9000)
                var digits = term.Replace(",", "");
                var isNumeric = digits.Any(char.IsDigit) && digits.All(ch => char.IsDigit(ch) || ch == '.');

                var salaryHits = new List<decimal?>();
                if (isNumeric)
                {
                    // (4.2) ค้นด้วยตัวเลขได้เฉพาะเงินเดือนที่มีสิทธิ์เห็น (ไม่งั้นเดาเงินเดือนคนอื่นจากผลค้นหาได้)
                    salaryPool ??= await db.Contacts.AsNoTracking()
                        .Where(c => c.Salary != null && (all || EF.Parameter(visible).Contains(c.Id)))
                        .Select(c => c.Salary)
                        .Distinct()
                        .ToListAsync();

                    salaryHits = salaryPool
                        .Where(s => s!.Value.ToString("0.##", CultureInfo.InvariantCulture).Contains(digits))
                        .ToList();
                }

                var hasSalaryHit = salaryHits.Count > 0; // ป้องกัน Contains ของรายการว่าง

                query = query.Where(c =>
                    c.FirstName.Contains(term) ||
                    c.LastName.Contains(term) ||
                    c.Phone.Contains(term) ||
                    c.Email.Contains(term) ||
                    (c.Team != null && (
                        c.Team.Name.Contains(term) ||
                        c.Team.Department.Name.Contains(term) ||
                        c.Team.Department.Division.Name.Contains(term))) ||
                    (c.Role != null && c.Role.Name.Contains(term)) ||
                    (c.SubRole != null && c.SubRole.Name.Contains(term)) ||
                    (hasSalaryHit && (all || EF.Parameter(visible).Contains(c.Id)) && salaryHits.Contains(c.Salary)));
            }
        }

        if (f.DivisionId is int divisionId)
            query = query.Where(c => c.Team != null && c.Team.Department.DivisionId == divisionId);
        if (f.DepartmentId is int departmentId)
            query = query.Where(c => c.Team != null && c.Team.DepartmentId == departmentId);
        if (f.TeamId is int teamId)
            query = query.Where(c => c.TeamId == teamId);
        if (f.RoleId is int roleId)
            query = query.Where(c => c.RoleId == roleId);

        return query;
    }

    // เรียงตามคอลัมน์และทิศทาง, ตัวสุดท้ายใช้ Id กันผลสลับกันเมื่อค่าเท่ากัน
    private static IQueryable<Contact> Order(IQueryable<Contact> query, ContactFilter f, SalaryScope scope)
    {
        var all = scope.All;
        var visible = scope.VisibleIds;
        IOrderedQueryable<Contact> ordered = f.Sort switch
        {
            "lastName" => f.Desc
                ? query.OrderByDescending(c => c.LastName).ThenByDescending(c => c.FirstName)
                : query.OrderBy(c => c.LastName).ThenBy(c => c.FirstName),
            "team" => f.Desc
                ? query.OrderByDescending(c => c.Team!.Name)
                : query.OrderBy(c => c.Team!.Name),
            // (4.2) เรียงด้วยเงินเดือนที่ผ่านการซ่อนแล้ว: คนที่ไม่มีสิทธิ์เห็นจะถูกนับเป็นค่าว่าง
            // ไม่งั้นลำดับแถวจะบอกได้ว่าใครเงินเดือนมากกว่าใคร
            "salary" => f.Desc
                ? query.OrderByDescending(c => all || EF.Parameter(visible).Contains(c.Id) ? c.Salary : null)
                : query.OrderBy(c => all || EF.Parameter(visible).Contains(c.Id) ? c.Salary : null),
            _ => f.Desc
                ? query.OrderByDescending(c => c.FirstName).ThenByDescending(c => c.LastName)
                : query.OrderBy(c => c.FirstName).ThenBy(c => c.LastName)
        };
        return ordered.ThenBy(c => c.Id);
    }

    // Select เฉพาะคอลัมน์ที่แสดง (ไม่มี Password) และเงินเดือนเฉพาะที่มีสิทธิ์เห็น (4.2)
    // EF.Parameter: ส่งรายการ Id เป็นพารามิเตอร์ JSON ตัวเดียว (OPENJSON) แทนพารามิเตอร์ทีละตัว
    // หัวหน้าที่มีลูกน้องหลายพันคนจะไม่ชนเพดาน 2,100 พารามิเตอร์ของ SQL Server
    private static IQueryable<ContactListItem> Project(IQueryable<Contact> query, SalaryScope scope)
    {
        var all = scope.All;
        var visible = scope.VisibleIds;
        return query.Select(c => new ContactListItem(
            c.Id,
            c.FirstName,
            c.LastName,
            c.Phone,
            c.Email,
            c.Team == null ? null : c.Team.Department.Division.Name,
            c.Team == null ? null : c.Team.Department.Name,
            c.Team == null ? null : c.Team.Name,
            c.Role == null ? null : c.Role.Name,
            c.Manager == null ? null : c.Manager.FirstName + " " + c.Manager.LastName,
            c.SubRole == null ? null : c.SubRole.Name,
            all || EF.Parameter(visible).Contains(c.Id) ? c.Salary : null,
            all || EF.Parameter(visible).Contains(c.Id)));
    }

    // ================= รายละเอียด =================

    // ใช้ Select projection (ไม่มี Include) ดึงเฉพาะคอลัมน์ที่แสดง; 3 query ต่อหน้า ไม่ขึ้นกับจำนวนลูกน้อง
    public async Task<ContactDetailsViewModel?> GetDetailsAsync(int id, SalaryScope scope)
    {
        var canSee = scope.CanSee(id); // ตัดสินก่อน query: ถ้าไม่มีสิทธิ์ SQL จะไม่ดึงเงินเดือนมาเลย
        var now = DateTime.UtcNow;
        var contact = await db.Contacts.AsNoTracking()
            .Where(c => c.Id == id)
            .Select(c => new ContactDetailsItem(
                c.Id,
                c.FirstName,
                c.LastName,
                c.Phone,
                c.Email,
                canSee ? c.Salary : null,
                c.Team == null ? null : c.Team.Department.Division.Name,
                c.Team == null ? null : c.Team.Department.Name,
                c.Team == null ? null : c.Team.Name,
                c.Role == null ? null : c.Role.Name,
                c.SubRole == null ? null : c.SubRole.Name,
                c.ManagerId,
                c.Manager == null ? null : c.Manager.FirstName + " " + c.Manager.LastName,
                c.CreatedAt,
                c.UpdatedAt,
                canSee,
                c.LockoutEnd > now ? c.LockoutEnd : null))
            .FirstOrDefaultAsync();
        if (contact is null) return null;

        // ลูกน้องตรง: query แยก 1 ครั้ง (ไม่วนลูปนับทีละคน จึงไม่เกิด N+1)
        var subordinates = await db.Contacts.AsNoTracking()
            .Where(c => c.ManagerId == id)
            .OrderBy(c => c.FirstName).ThenBy(c => c.LastName)
            .Select(c => new SubordinateItem(c.Id, c.FirstName + " " + c.LastName, c.Role == null ? null : c.Role.Name))
            .ToListAsync();

        // (3.6) ประวัติเงินเดือน ใหม่สุดก่อน (ใช้ index ContactId + CreatedAt)
        // (4.2) ไม่มีสิทธิ์เห็นเงินเดือน = ไม่ query ประวัติเลย
        var salaryHistory = !canSee ? [] : await db.SalaryHistories.AsNoTracking()
            .Where(h => h.ContactId == id)
            .OrderByDescending(h => h.CreatedAt).ThenByDescending(h => h.Id)
            .Take(50)
            .Select(h => new SalaryHistoryItem(h.CreatedAt, h.OldSalary, h.NewSalary, h.Source, h.Percent, h.ChangedBy))
            .ToListAsync();

        return new ContactDetailsViewModel(contact, subordinates, salaryHistory);
    }

    // ฟอร์มแก้ไข: อ่านอย่างเดียว ไม่ติดตาม และไม่ส่ง hash รหัสผ่านออกไป
    public async Task<Contact?> GetForEditAsync(int id)
    {
        var contact = await db.Contacts.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id);
        if (contact is not null) contact.Password = string.Empty;
        return contact;
    }

    // ================= ตรวจสอบก่อนบันทึก =================

    public Task<bool> IsEmailTakenAsync(string email, int? excludeId = null) =>
        db.Contacts.AnyAsync(c => c.Email == email && (excludeId == null || c.Id != excludeId));

    // ทีม/ตำแหน่ง/ความสัมพันธ์/หัวหน้ามีอยู่จริง และหัวหน้าไม่วนเป็นลูปกลับมาหาตัวเอง
    public async Task<List<FieldError>> ValidateReferencesAsync(Contact input, int? contactId)
    {
        var errors = new List<FieldError>();

        if (input.TeamId is int teamId && !await db.Teams.AnyAsync(tm => tm.Id == teamId))
            errors.Add(new(nameof(Contact.TeamId), "err.teamNotFound"));
        if (input.RoleId is int roleId && !await db.Roles.AnyAsync(r => r.Id == roleId))
            errors.Add(new(nameof(Contact.RoleId), "err.roleNotFound"));
        if (input.SubRoleId is int subRoleId && !await db.SubRoles.AnyAsync(s => s.Id == subRoleId))
            errors.Add(new(nameof(Contact.SubRoleId), "err.subRoleNotFound"));

        if (input.ManagerId is int managerId)
        {
            if (contactId == managerId)
                errors.Add(new(nameof(Contact.ManagerId), "err.managerSelf"));
            else if (!await db.Contacts.AnyAsync(c => c.Id == managerId))
                errors.Add(new(nameof(Contact.ManagerId), "err.managerNotFound"));
            else if (contactId is int editing && await WouldCreateCycleAsync(editing, managerId))
                errors.Add(new(nameof(Contact.ManagerId), "err.managerLoop"));
        }
        return errors;
    }

    // ดึงสายหัวหน้าของ managerId ขึ้นไปทั้งสายใน query เดียว (recursive CTE) แล้วให้ ManagerChain ตัดสิน
    // (เดิมวนลูปถาม DB ทีละชั้น = N query ตามความลึก)
    public async Task<bool> WouldCreateCycleAsync(int contactId, int managerId)
    {
        var chain = await db.Database.SqlQuery<ChainRow>($"""
            WITH chain AS (
                SELECT c.Id, c.ManagerId, 0 AS Depth
                FROM Contacts AS c
                WHERE c.Id = {managerId} AND c.IsDeleted = 0
                UNION ALL
                SELECT c.Id, c.ManagerId, chain.Depth + 1
                FROM Contacts AS c
                INNER JOIN chain ON c.Id = chain.ManagerId
                WHERE chain.Depth < 99 AND c.IsDeleted = 0  -- ต่ำกว่า MAXRECURSION ค่าเริ่มต้น (100)
            )
            SELECT Id, ManagerId FROM chain
            """).ToListAsync();

        var managerOf = chain.GroupBy(r => r.Id).ToDictionary(g => g.Key, g => g.First().ManagerId);
        return ManagerChain.CreatesCycle(contactId, managerId, id => managerOf.GetValueOrDefault(id));
    }

    private sealed class ChainRow
    {
        public int Id { get; set; }
        public int? ManagerId { get; set; }
    }

    // ================= เพิ่ม / แก้ไข / ลบ / กู้คืน =================

    public async Task<SaveStatus> CreateAsync(Contact contact, string rawPassword)
    {
        contact.Password = _hasher.HashPassword(contact, rawPassword);
        db.Contacts.Add(contact);
        try
        {
            await db.SaveChangesAsync();
            return SaveStatus.Ok;
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, EmailIndex))
        {
            // (3.1) อีก request บันทึกอีเมลเดียวกันไปก่อน ระหว่างที่เราเช็ค IsEmailTakenAsync ผ่านแล้ว
            db.Entry(contact).State = EntityState.Detached;
            return SaveStatus.EmailTaken;
        }
    }

    // ค่าที่ผู้ใช้แก้ได้ในหน้าแก้ไข (ค่าอื่น เช่น IsDeleted, CreatedAt ห้ามรับจากฟอร์ม)
    public async Task<UpdateResult> UpdateAsync(int id, Contact input, EditPermissions perms)
    {
        var contact = await db.Contacts.FirstOrDefaultAsync(c => c.Id == id);
        if (contact is null) return new(SaveStatus.Deleted);

        // (3.4) ให้ EF เทียบกับ RowVersion ที่หน้าฟอร์มได้ไปตอนเปิด ไม่ใช่ค่าที่เพิ่งโหลดเมื่อกี้
        db.Entry(contact).Property(c => c.RowVersion).OriginalValue = input.RowVersion;

        contact.FirstName = input.FirstName;
        contact.LastName = input.LastName;
        contact.Phone = input.Phone;
        contact.Email = input.Email;
        contact.TeamId = input.TeamId;
        contact.SubRoleId = input.SubRoleId;
        contact.RoleId = input.RoleId;
        // (4.2) เงินเดือนและหัวหน้าแก้ได้เฉพาะ Admin
        // หัวหน้าด้วย เพราะถ้าคนทั่วไปตั้งตัวเองเป็นหัวหน้าของใครก็ได้ จะเห็นเงินเดือนคนนั้นทันที
        if (perms.CanChangeManager) contact.ManagerId = input.ManagerId;
        if (perms.CanChangeSalary) contact.Salary = input.Salary;
        if (perms.CanChangePassword && !string.IsNullOrEmpty(input.Password))
        {
            contact.Password = _hasher.HashPassword(contact, input.Password);
            // (4.3) Admin ตั้งรหัสใหม่ให้ = ปลดล็อกบัญชีไปด้วย
            contact.AccessFailedCount = 0;
            contact.LockoutEnd = null;
        }

        if (perms.CanSetAdmin && contact.IsAdmin != input.IsAdmin)
        {
            // (4.1) ต้องเหลือ Admin อย่างน้อย 1 คนเสมอ
            if (!input.IsAdmin && !await db.Contacts.AnyAsync(c => c.IsAdmin && c.Id != id))
                return new(SaveStatus.LastAdmin);
            contact.IsAdmin = input.IsAdmin;
        }

        try
        {
            await db.SaveChangesAsync();
            return new(SaveStatus.Ok);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            // (3.4) มีคนบันทึกพนักงานคนนี้ไปก่อนหลังจากที่เราเปิดฟอร์ม
            var dbValues = await ex.Entries.Single().GetDatabaseValuesAsync();
            if (dbValues is null || dbValues.GetValue<bool>(nameof(Contact.IsDeleted)))
                return new(SaveStatus.Deleted);

            var latest = (Contact)dbValues.ToObject();
            return new(SaveStatus.Concurrency, latest, await GetReferenceNamesAsync(latest));
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, EmailIndex))
        {
            return new(SaveStatus.EmailTaken);
        }
    }

    // ชื่อของทีม/ตำแหน่ง/ความสัมพันธ์/หัวหน้า (ดึงเฉพาะที่มีค่า) ใช้แสดงค่าล่าสุดตอนแก้ทับกัน
    private async Task<ReferenceNames> GetReferenceNamesAsync(Contact c) =>
        new(
            c.TeamId is null ? null : await db.Teams.AsNoTracking().Where(x => x.Id == c.TeamId).Select(x => x.Name).FirstOrDefaultAsync(),
            c.RoleId is null ? null : await db.Roles.AsNoTracking().Where(x => x.Id == c.RoleId).Select(x => x.Name).FirstOrDefaultAsync(),
            c.SubRoleId is null ? null : await db.SubRoles.AsNoTracking().Where(x => x.Id == c.SubRoleId).Select(x => x.Name).FirstOrDefaultAsync(),
            c.ManagerId is null ? null : await db.Contacts.AsNoTracking().Where(x => x.Id == c.ManagerId)
                .Select(x => x.FirstName + " " + x.LastName).FirstOrDefaultAsync());

    // (3.3) soft delete + ปลดลูกน้องให้ไม่มีหัวหน้า ใน SaveChanges เดียว (transaction เดียว)
    // คืนชื่อคนที่ถูกลบ หรือ null ถ้าไม่พบ
    public async Task<string?> SoftDeleteAsync(int id)
    {
        var contact = await db.Contacts.FirstOrDefaultAsync(c => c.Id == id);
        if (contact is null) return null;

        contact.IsDeleted = true;
        contact.DeletedAt = DateTime.UtcNow;

        var subordinates = await db.Contacts.Where(c => c.ManagerId == id).ToListAsync();
        foreach (var sub in subordinates) sub.ManagerId = null;

        // (capstone) ใบลาที่ยังรออนุมัติของคนที่ถูกลบ → ยกเลิก ไม่ให้ค้างอยู่ในกล่องอนุมัติ
        // (ใบที่อนุมัติแล้วเก็บไว้เป็นประวัติ) — อยู่ใน SaveChanges เดียวกัน ถ้าล้มก็ไม่มีอะไรถูกบันทึก
        var pendingLeaves = await db.LeaveRequests
            .Where(r => r.ContactId == id && r.Status == LeaveStatus.Pending)
            .ToListAsync();
        foreach (var leave in pendingLeaves) leave.Status = LeaveStatus.Cancelled;

        await db.SaveChangesAsync();
        return $"{contact.FirstName} {contact.LastName}";
    }

    public Task<List<DeletedContactItem>> GetDeletedAsync() =>
        db.Contacts.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.IsDeleted)
            .OrderByDescending(c => c.DeletedAt)
            .Select(c => new DeletedContactItem(
                c.Id,
                c.FirstName + " " + c.LastName,
                c.Email,
                c.Team == null ? null : c.Team.Name,
                c.DeletedAt))
            .ToListAsync();

    public async Task<RestoreResult> RestoreAsync(int id)
    {
        var contact = await db.Contacts.IgnoreQueryFilters()
            .FirstOrDefaultAsync(c => c.Id == id && c.IsDeleted);
        if (contact is null) return new(SaveStatus.NotFound);

        var name = $"{contact.FirstName} {contact.LastName}";

        // ระหว่างที่ถูกลบ อาจมีคนใหม่ใช้อีเมลนี้ไปแล้ว (index อนุญาตเพราะนับเฉพาะคนที่ยังไม่ถูกลบ)
        if (await db.Contacts.AnyAsync(c => c.Email == contact.Email))
            return new(SaveStatus.EmailTaken, name, contact.Email);

        // หัวหน้าเดิมอาจถูกลบไปแล้ว: ปล่อยว่างไว้ ไม่ให้ชี้ไปหาคนที่มองไม่เห็น
        if (contact.ManagerId is int managerId && !await db.Contacts.AnyAsync(c => c.Id == managerId))
            contact.ManagerId = null;

        contact.IsDeleted = false;
        contact.DeletedAt = null;
        try
        {
            await db.SaveChangesAsync();
            return new(SaveStatus.Ok, name, contact.Email);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, EmailIndex))
        {
            return new(SaveStatus.EmailTaken, name, contact.Email);
        }
    }

    // ================= ตัวเลือก dropdown =================

    public async Task<ContactLookups> GetLookupsAsync(int? excludeContactId, int? selectedTeamId)
    {
        var divisions = await db.Divisions.AsNoTracking().OrderBy(d => d.Name)
            .Select(d => new IdName(d.Id, d.Name)).ToListAsync();

        var departments = await db.Departments.AsNoTracking().OrderBy(d => d.Name)
            .Select(d => new OrgOption(d.Id, d.Name, d.DivisionId)).ToListAsync();

        var teams = await db.Teams.AsNoTracking().OrderBy(tm => tm.Name)
            .Select(tm => new OrgOption(tm.Id, tm.Name, tm.DepartmentId)).ToListAsync();

        // หาฝ่ายและแผนกของทีมที่เลือกไว้ จาก list ที่โหลดมาแล้ว (ไม่ต้อง query เพิ่ม)
        int? selDepartment = teams.FirstOrDefault(tm => tm.Id == selectedTeamId)?.ParentId;
        int? selDivision = departments.FirstOrDefault(d => d.Id == selDepartment)?.ParentId;

        var roles = await db.Roles.AsNoTracking().OrderBy(r => r.Name)
            .Select(r => new IdName(r.Id, r.Name)).ToListAsync();

        var subRoles = await db.SubRoles.AsNoTracking().OrderBy(s => s.Name)
            .Select(s => new IdName(s.Id, s.Role == null ? s.Name : s.Name + " (" + s.Role.Name + ")"))
            .ToListAsync();

        var managers = await db.Contacts.AsNoTracking()
            .Where(c => excludeContactId == null || c.Id != excludeContactId)
            .OrderBy(c => c.FirstName)
            .Select(c => new IdName(c.Id, c.FirstName + " " + c.LastName))
            .ToListAsync();

        return new ContactLookups(divisions, departments, teams, roles, subRoles, managers, selDivision, selDepartment);
    }

    public async Task<FilterLookups> GetFilterLookupsAsync()
    {
        var divisions = await db.Divisions.AsNoTracking().OrderBy(d => d.Name)
            .Select(d => new IdName(d.Id, d.Name)).ToListAsync();

        var departments = await db.Departments.AsNoTracking()
            .OrderBy(d => d.Division.Name).ThenBy(d => d.Name)
            .Select(d => new IdName(d.Id, d.Division.Name + " / " + d.Name)).ToListAsync();

        var teams = await db.Teams.AsNoTracking()
            .OrderBy(tm => tm.Department.Division.Name).ThenBy(tm => tm.Department.Name).ThenBy(tm => tm.Name)
            .Select(tm => new IdName(tm.Id, tm.Department.Division.Name + " / " + tm.Department.Name + " / " + tm.Name))
            .ToListAsync();

        var roles = await db.Roles.AsNoTracking().OrderBy(r => r.Name)
            .Select(r => new IdName(r.Id, r.Name)).ToListAsync();

        return new FilterLookups(divisions, departments, teams, roles);
    }
}
