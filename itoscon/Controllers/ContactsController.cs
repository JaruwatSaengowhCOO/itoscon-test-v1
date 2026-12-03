using itoscon.Models;
using itoscon.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using System.Security.Claims;

namespace itoscon.Controllers;

// (4.6) query และการบันทึกทั้งหมดอยู่ใน ContactService — controller ดูแลเฉพาะงานของ HTTP
// (รับค่า, ModelState, TempData, เลือก View)
[Authorize]
public class ContactsController(
    ContactService contacts, AccountService accounts, ContactImportService importer, IStaticText t) : Controller
{
    // over-posting: รับเฉพาะช่องที่อยู่ในฟอร์ม
    // IsAdmin อยู่ใน Bind แต่ controller จะทิ้งค่าที่ส่งมาถ้าคนกดไม่ใช่ Admin (4.1)
    private const string CreateBind = "FirstName,LastName,Phone,Email,Password,TeamId,RoleId,SubRoleId,ManagerId,Salary,IsAdmin";
    private const string EditBind = "Id,FirstName,LastName,Phone,Email,Password,TeamId,RoleId,SubRoleId,ManagerId,Salary,RowVersion,IsAdmin";

    // GET: /Contacts?search=&divisionId=&departmentId=&teamId=&roleId=&sort=&desc=&pageSize=&page=
    public async Task<IActionResult> Index([FromQuery] ContactListViewModel vm)
    {
        // รับเฉพาะค่าที่อนุญาต
        vm.Sort = vm.Sort is "name" or "lastName" or "team" or "salary" ? vm.Sort : "name";
        vm.PageSize = vm.PageSize is 10 or 25 or 50 ? vm.PageSize : 10;
        vm.Search = vm.Search?.Trim();

        var page = await contacts.GetPageAsync(vm.ToFilter(), Math.Max(1, vm.Page), vm.PageSize, await SalaryScopeAsync());
        vm.Items = page.Items;
        vm.TotalCount = page.TotalCount;
        vm.Page = page.Page;

        await LoadFilterListsAsync(vm);
        return View(vm);
    }

    // GET: /Contacts/Export?ตัวกรองเดียวกับหน้ารายชื่อ  (4.7) ส่งออก CSV
    // UTF-8 พร้อม BOM ให้ Excel เปิดภาษาไทยได้ไม่เพี้ยน; เงินเดือนที่ไม่มีสิทธิ์เห็นเป็นช่องว่าง (4.2)
    public async Task<IActionResult> Export([FromQuery] ContactListViewModel vm)
    {
        vm.Sort = vm.Sort is "name" or "lastName" or "team" or "salary" ? vm.Sort : "name";
        vm.Search = vm.Search?.Trim();
        var rows = await contacts.GetForExportAsync(vm.ToFilter(), await SalaryScopeAsync());

        var header = new[]
        {
            t["field.firstName"], t["field.lastName"], t["field.phone"], t["field.email"],
            t["field.division"], t["field.department"], t["field.team"], t["field.role"],
            t["field.subRole"], t["field.manager"], t["field.salary"]
        };
        var lines = rows.Select(c => (IReadOnlyList<string?>)new[]
        {
            c.FirstName, c.LastName, c.Phone, c.Email,
            c.DivisionName, c.DepartmentName, c.TeamName, c.RoleName,
            c.SubRoleName, c.ManagerName,
            c.CanSeeSalary ? c.Salary?.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) : null
        });

        var bytes = Csv.Build(lines.Prepend(header));
        var fileName = $"contacts-{DisplayTime.ToLocal(DateTime.UtcNow):yyyyMMdd-HHmm}.csv";
        return File(bytes, "text/csv; charset=utf-8", fileName);
    }

    // GET: /Contacts/Import  (4.8) นำเข้าพนักงานจาก CSV — เฉพาะ Admin (ตั้งเงินเดือน/หัวหน้าให้คนอื่นได้)
    [Authorize(Policy = Policies.Admin)]
    public IActionResult Import() => View(new ImportResult(0, 0, []));

    // GET: /Contacts/ImportTemplate  ไฟล์ตัวอย่าง (UTF-8 BOM)
    [Authorize(Policy = Policies.Admin)]
    public IActionResult ImportTemplate() =>
        File(ContactImportService.BuildTemplate(), "text/csv; charset=utf-8", "contacts-import-template.csv");

    // POST: /Contacts/Import
    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = Policies.Admin)]
    [RequestSizeLimit(ContactImportService.MaxFileBytes + 64 * 1024)] // เผื่อส่วนหัวของ multipart
    public async Task<IActionResult> Import(IFormFile? file)
    {
        if (file is null || file.Length == 0)
            return View(new ImportResult(0, 0, [new ImportError(0, "-", null, t["import.err.empty"])]));
        if (file.Length > ContactImportService.MaxFileBytes)
            return View(new ImportResult(0, 0, [new ImportError(0, "-", null, t["import.err.tooLarge"])]));

        using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer);
        var result = await importer.ImportAsync(buffer.ToArray());
        if (!result.Success) return View(result);

        TempData["Message"] = string.Format(t["import.msg.done"], result.Imported);
        return RedirectToAction(nameof(Index));
    }

    // GET: /Contacts/Details/5
    public async Task<IActionResult> Details(int id)
    {
        var model = await contacts.GetDetailsAsync(id, await SalaryScopeAsync());
        return model is null ? NotFound() : View(model);
    }

    // GET: /Contacts/Create
    public async Task<IActionResult> Create()
    {
        SetCreatePermissions();
        await LoadLookupsAsync(null, null);
        return View(new Contact());
    }

    // POST: /Contacts/Create
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create([Bind(CreateBind)] Contact contact)
    {
        SetCreatePermissions();
        contact.Email = (contact.Email ?? string.Empty).Trim();
        if (!User.IsAdmin())
        {
            contact.IsAdmin = false; // (4.1) คนทั่วไปสร้าง Admin ไม่ได้ แม้จะแก้ฟอร์มส่งมาเอง
            contact.Salary = null;   // (4.2) ตั้งเงินเดือนได้เฉพาะ Admin
        }

        if (ModelState.IsValid && await contacts.IsEmailTakenAsync(contact.Email))
            ModelState.AddModelError(nameof(Contact.Email), t["err.emailDuplicate"]);
        if (ModelState.IsValid)
            AddErrors(await contacts.ValidateReferencesAsync(contact, null));

        if (ModelState.IsValid)
        {
            var status = await contacts.CreateAsync(contact, contact.Password);
            if (status == SaveStatus.Ok)
            {
                TempData["Message"] = string.Format(t["msg.contactAdded"], $"{contact.FirstName} {contact.LastName}");
                return RedirectToAction(nameof(Index));
            }
            ModelState.AddModelError(nameof(Contact.Email), t["err.emailDuplicate"]);
        }

        contact.Password = string.Empty; // ไม่ส่งรหัสผ่าน/hash กลับไปที่ฟอร์ม
        await LoadLookupsAsync(null, contact.TeamId);
        return View(contact);
    }

    // GET: /Contacts/Edit/5
    public async Task<IActionResult> Edit(int id)
    {
        var contact = await contacts.GetForEditAsync(id);
        if (contact is null) return NotFound();
        if (!CanEdit(contact)) return Forbid();

        // (4.2) ไม่ส่งเงินเดือนที่ไม่มีสิทธิ์เห็นออกไปในฟอร์ม
        if (!(await SalaryScopeAsync()).CanSee(id)) contact.Salary = null;

        SetEditPermissions(id);
        await LoadLookupsAsync(id, contact.TeamId);
        return View(contact);
    }

    // POST: /Contacts/Edit/5
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(int id, [Bind(EditBind)] Contact input)
    {
        if (id != input.Id) return BadRequest();

        // (4.1) ตรวจสิทธิ์จากค่าใน DB ไม่ใช่จากฟอร์ม
        var current = await contacts.GetForEditAsync(id);
        if (current is null)
        {
            TempData["Error"] = t["err.deletedByOther"];
            return RedirectToAction(nameof(Index));
        }
        if (!CanEdit(current)) return Forbid();

        var perms = SetEditPermissions(id);
        input.Email = (input.Email ?? string.Empty).Trim();

        // (4.2) ช่องที่ไม่มีสิทธิ์แก้: ใช้ค่าเดิมจาก DB แทนค่าที่ฟอร์มส่งมา (และไม่เผยเงินเดือนที่ไม่มีสิทธิ์เห็น)
        if (!perms.CanChangeManager) input.ManagerId = current.ManagerId;
        if (!perms.CanChangeSalary)
            input.Salary = (await SalaryScopeAsync()).CanSee(id) ? current.Salary : null;

        // รหัสผ่านเป็นทางเลือกในหน้านี้ ยกเลิก Required แล้วตรวจความยาวเองเมื่อมีการกรอก
        // (4.1) เฉพาะ Admin ตั้งรหัสผ่านให้คนอื่นได้ — ไม่งั้นคนทั่วไปจะตั้งรหัสของ Admin แล้ว login แทนได้
        ModelState.Remove(nameof(Contact.Password));
        if (!perms.CanChangePassword) input.Password = string.Empty;
        if (!string.IsNullOrEmpty(input.Password) && (input.Password.Length < 6 || input.Password.Length > 100))
            ModelState.AddModelError(nameof(Contact.Password), t["err.passwordLength"]);

        // (4.1) ถอนสิทธิ์ Admin ของตัวเองไม่ได้ (กันล็อกตัวเองออก)
        if (perms.CanSetAdmin && id == User.UserId() && current.IsAdmin && !input.IsAdmin)
            ModelState.AddModelError(nameof(Contact.IsAdmin), t["err.cannotRemoveOwnAdmin"]);

        if (ModelState.IsValid && await contacts.IsEmailTakenAsync(input.Email, id))
            ModelState.AddModelError(nameof(Contact.Email), t["err.emailDuplicate"]);
        if (ModelState.IsValid)
            AddErrors(await contacts.ValidateReferencesAsync(input, id));

        if (!ModelState.IsValid)
            return await EditViewAsync(id, input);

        var result = await contacts.UpdateAsync(id, input, perms);
        switch (result.Status)
        {
            case SaveStatus.Ok:
                TempData["Message"] = string.Format(t["msg.contactUpdated"], $"{input.FirstName} {input.LastName}");
                return RedirectToAction(nameof(Index));

            case SaveStatus.Deleted:
                TempData["Error"] = t["err.deletedByOther"];
                return RedirectToAction(nameof(Index));

            case SaveStatus.EmailTaken:
                ModelState.AddModelError(nameof(Contact.Email), t["err.emailDuplicate"]);
                return await EditViewAsync(id, input);

            case SaveStatus.LastAdmin:
                ModelState.AddModelError(nameof(Contact.IsAdmin), t["err.lastAdmin"]);
                return await EditViewAsync(id, input);

            default: // Concurrency (3.4)
                AddConcurrencyMessages(input, result.Latest!, result.LatestNames!, perms);
                // ให้ฟอร์มถือ RowVersion ล่าสุด: ถ้าผู้ใช้ดูแล้วยังยืนยันกดบันทึกอีกครั้ง จะเขียนทับได้
                input.RowVersion = result.Latest!.RowVersion;
                ModelState.Remove(nameof(Contact.RowVersion));
                return await EditViewAsync(id, input);
        }
    }

    // GET: /Contacts/Delete/5  (4.1) ลบได้เฉพาะ Admin
    [Authorize(Policy = Policies.Admin)]
    public async Task<IActionResult> Delete(int id)
    {
        var contact = await contacts.GetForEditAsync(id);
        return contact is null ? NotFound() : View(contact);
    }

    // POST: /Contacts/Delete/5
    [HttpPost, ActionName("Delete")]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = Policies.Admin)]
    public async Task<IActionResult> DeleteConfirmed(int id)
    {
        if (id.ToString() == User.FindFirstValue(ClaimTypes.NameIdentifier))
        {
            TempData["Error"] = t["err.cannotDeleteSelf"];
            return RedirectToAction(nameof(Index));
        }

        var name = await contacts.SoftDeleteAsync(id);
        if (name is not null)
            TempData["Message"] = string.Format(t["msg.contactDeleted"], name);
        return RedirectToAction(nameof(Index));
    }

    // GET: /Contacts/Deleted  (3.3) รายชื่อคนที่ถูกลบ เพื่อกู้คืน
    [Authorize(Policy = Policies.Admin)]
    public async Task<IActionResult> Deleted() => View(await contacts.GetDeletedAsync());

    // POST: /Contacts/Restore/5  (3.3)
    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = Policies.Admin)]
    public async Task<IActionResult> Restore(int id)
    {
        var result = await contacts.RestoreAsync(id);
        switch (result.Status)
        {
            case SaveStatus.NotFound:
                return NotFound();
            case SaveStatus.EmailTaken:
                TempData["Error"] = string.Format(t["err.restoreEmailTaken"], result.Name, result.Email);
                break;
            default:
                TempData["Message"] = string.Format(t["msg.contactRestored"], result.Name);
                break;
        }
        return RedirectToAction(nameof(Deleted));
    }

    // POST: /Contacts/Unlock/5  (4.3) Admin ปลดล็อกบัญชีที่ใส่รหัสผิดเกินกำหนด
    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = Policies.Admin)]
    public async Task<IActionResult> Unlock(int id)
    {
        await accounts.UnlockAsync(id);
        TempData["Message"] = t["msg.accountUnlocked"];
        return RedirectToAction(nameof(Details), new { id });
    }

    // ---------- helpers ----------

    // (4.1) คนทั่วไปแก้บัญชีของ Admin ไม่ได้ (Admin แก้ได้ทุกคน)
    private bool CanEdit(Contact target) => User.IsAdmin() || !target.IsAdmin;

    // สิ่งที่คนที่ login อยู่แก้ได้ในหน้าแก้ไข → ใช้ทั้งตอนแสดงฟอร์มและตอนบันทึก
    private EditPermissions SetEditPermissions(int id)
    {
        var isAdmin = User.IsAdmin();
        var perms = new EditPermissions(
            CanChangePassword: isAdmin, CanSetAdmin: isAdmin, CanChangeSalary: isAdmin, CanChangeManager: isAdmin);
        ViewData["ShowPassword"] = perms.CanChangePassword;
        ViewData["PasswordOptional"] = true;
        ViewData["CanSetAdmin"] = perms.CanSetAdmin;
        ViewData["CanEditSalary"] = perms.CanChangeSalary;
        ViewData["CanEditManager"] = perms.CanChangeManager;
        return perms;
    }

    // หน้าเพิ่มพนักงาน: ทุกคนเลือกหัวหน้าได้ (คนใหม่ยังไม่มีเงินเดือน จึงไม่ทำให้เห็นเงินเดือนใคร)
    private void SetCreatePermissions()
    {
        ViewData["ShowPassword"] = true;
        ViewData["CanSetAdmin"] = User.IsAdmin();
        ViewData["CanEditSalary"] = User.IsAdmin();
        ViewData["CanEditManager"] = true;
    }

    // (4.2) เงินเดือนที่ผู้ใช้คนนี้เห็นได้ (Admin = ทุกคน, คนทั่วไป = ตัวเอง + ลูกน้องทั้งสาย)
    private SalaryScope? _salaryScope;
    private async Task<SalaryScope> SalaryScopeAsync() =>
        _salaryScope ??= await contacts.GetSalaryScopeAsync(User.UserId(), User.IsAdmin());

    private void AddErrors(IEnumerable<FieldError> errors)
    {
        foreach (var e in errors) ModelState.AddModelError(e.Field, t[e.MessageKey]);
    }

    private async Task<IActionResult> EditViewAsync(int id, Contact input)
    {
        input.Password = string.Empty;
        await LoadLookupsAsync(id, input.TeamId);
        return View(nameof(Edit), input);
    }

    // (3.4) แจ้งเตือนรวม + ใต้แต่ละช่องที่ค่าในระบบตอนนี้ต่างจากที่ผู้ใช้กรอก
    private void AddConcurrencyMessages(Contact input, Contact latest, ReferenceNames names, EditPermissions perms)
    {
        ModelState.AddModelError(string.Empty, t["err.concurrency"]);

        void Diff(string field, object? mine, object? theirs, string? display = null)
        {
            if (!Equals(mine, theirs))
                ModelState.AddModelError(field, string.Format(t["err.concurrencyCurrent"], display ?? theirs?.ToString() ?? "-"));
        }

        Diff(nameof(Contact.FirstName), input.FirstName, latest.FirstName);
        Diff(nameof(Contact.LastName), input.LastName, latest.LastName);
        Diff(nameof(Contact.Phone), input.Phone, latest.Phone);
        Diff(nameof(Contact.Email), input.Email, latest.Email);
        if (perms.CanChangeSalary) // (4.2) ไม่บอกเงินเดือนล่าสุดกับคนที่ไม่มีสิทธิ์
            Diff(nameof(Contact.Salary), input.Salary, latest.Salary, latest.Salary?.ToString("N2"));
        Diff(nameof(Contact.TeamId), input.TeamId, latest.TeamId, names.Team);
        Diff(nameof(Contact.RoleId), input.RoleId, latest.RoleId, names.Role);
        Diff(nameof(Contact.SubRoleId), input.SubRoleId, latest.SubRoleId, names.SubRole);
        if (perms.CanChangeManager)
            Diff(nameof(Contact.ManagerId), input.ManagerId, latest.ManagerId, names.Manager);
    }

    // dropdown ของฟอร์มเพิ่ม/แก้ไข
    private async Task LoadLookupsAsync(int? excludeContactId, int? selectedTeamId)
    {
        var l = await contacts.GetLookupsAsync(excludeContactId, selectedTeamId);
        ViewData["Divisions"] = new SelectList(l.Divisions, nameof(IdName.Id), nameof(IdName.Name));
        ViewData["Departments"] = l.Departments;
        ViewData["Teams"] = l.Teams;
        ViewData["SelDivisionId"] = l.SelectedDivisionId;
        ViewData["SelDepartmentId"] = l.SelectedDepartmentId;
        ViewData["Roles"] = new SelectList(l.Roles, nameof(IdName.Id), nameof(IdName.Name));
        ViewData["SubRoles"] = new SelectList(l.SubRoles, nameof(IdName.Id), nameof(IdName.Name));
        ViewData["Managers"] = new SelectList(l.Managers, nameof(IdName.Id), nameof(IdName.Name));
    }

    // dropdown ของตัวกรอง (ใส่ค่าที่เลือกไว้แล้ว)
    private async Task LoadFilterListsAsync(ContactListViewModel vm)
    {
        var l = await contacts.GetFilterLookupsAsync();
        static List<SelectListItem> Items(List<IdName> list, int? selected) =>
            list.Select(x => new SelectListItem(x.Name, x.Id.ToString(), x.Id == selected)).ToList();

        vm.Divisions = Items(l.Divisions, vm.DivisionId);
        vm.Departments = Items(l.Departments, vm.DepartmentId);
        vm.Teams = Items(l.Teams, vm.TeamId);
        vm.Roles = Items(l.Roles, vm.RoleId);
    }
}
