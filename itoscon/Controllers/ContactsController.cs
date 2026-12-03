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
public class ContactsController(ContactService contacts, IStaticText t) : Controller
{
    // over-posting: รับเฉพาะช่องที่อยู่ในฟอร์ม
    private const string CreateBind = "FirstName,LastName,Phone,Email,Password,TeamId,RoleId,SubRoleId,ManagerId,Salary";
    private const string EditBind = "Id,FirstName,LastName,Phone,Email,Password,TeamId,RoleId,SubRoleId,ManagerId,Salary,RowVersion";

    // GET: /Contacts?search=&divisionId=&departmentId=&teamId=&roleId=&sort=&desc=&pageSize=&page=
    public async Task<IActionResult> Index([FromQuery] ContactListViewModel vm)
    {
        // รับเฉพาะค่าที่อนุญาต
        vm.Sort = vm.Sort is "name" or "lastName" or "team" or "salary" ? vm.Sort : "name";
        vm.PageSize = vm.PageSize is 10 or 25 or 50 ? vm.PageSize : 10;
        vm.Search = vm.Search?.Trim();

        var page = await contacts.GetPageAsync(vm.ToFilter(), Math.Max(1, vm.Page), vm.PageSize);
        vm.Items = page.Items;
        vm.TotalCount = page.TotalCount;
        vm.Page = page.Page;

        await LoadFilterListsAsync(vm);
        return View(vm);
    }

    // GET: /Contacts/Details/5
    public async Task<IActionResult> Details(int id)
    {
        var model = await contacts.GetDetailsAsync(id);
        return model is null ? NotFound() : View(model);
    }

    // GET: /Contacts/Create
    public async Task<IActionResult> Create()
    {
        ViewData["ShowPassword"] = true;
        await LoadLookupsAsync(null, null);
        return View(new Contact());
    }

    // POST: /Contacts/Create
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create([Bind(CreateBind)] Contact contact)
    {
        ViewData["ShowPassword"] = true;
        contact.Email = (contact.Email ?? string.Empty).Trim();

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

        ViewData["ShowPassword"] = true;
        ViewData["PasswordOptional"] = true;
        await LoadLookupsAsync(id, contact.TeamId);
        return View(contact);
    }

    // POST: /Contacts/Edit/5
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(int id, [Bind(EditBind)] Contact input)
    {
        ViewData["ShowPassword"] = true;
        ViewData["PasswordOptional"] = true;
        if (id != input.Id) return BadRequest();

        input.Email = (input.Email ?? string.Empty).Trim();

        // รหัสผ่านเป็นทางเลือกในหน้านี้ ยกเลิก Required แล้วตรวจความยาวเองเมื่อมีการกรอก
        ModelState.Remove(nameof(Contact.Password));
        if (!string.IsNullOrEmpty(input.Password) && (input.Password.Length < 6 || input.Password.Length > 100))
            ModelState.AddModelError(nameof(Contact.Password), t["err.passwordLength"]);

        if (ModelState.IsValid && await contacts.IsEmailTakenAsync(input.Email, id))
            ModelState.AddModelError(nameof(Contact.Email), t["err.emailDuplicate"]);
        if (ModelState.IsValid)
            AddErrors(await contacts.ValidateReferencesAsync(input, id));

        if (!ModelState.IsValid)
            return await EditViewAsync(id, input);

        var result = await contacts.UpdateAsync(id, input, input.Password);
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

            default: // Concurrency (3.4)
                AddConcurrencyMessages(input, result.Latest!, result.LatestNames!);
                // ให้ฟอร์มถือ RowVersion ล่าสุด: ถ้าผู้ใช้ดูแล้วยังยืนยันกดบันทึกอีกครั้ง จะเขียนทับได้
                input.RowVersion = result.Latest!.RowVersion;
                ModelState.Remove(nameof(Contact.RowVersion));
                return await EditViewAsync(id, input);
        }
    }

    // GET: /Contacts/Delete/5
    public async Task<IActionResult> Delete(int id)
    {
        var contact = await contacts.GetForEditAsync(id);
        return contact is null ? NotFound() : View(contact);
    }

    // POST: /Contacts/Delete/5
    [HttpPost, ActionName("Delete")]
    [ValidateAntiForgeryToken]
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
    public async Task<IActionResult> Deleted() => View(await contacts.GetDeletedAsync());

    // POST: /Contacts/Restore/5  (3.3)
    [HttpPost]
    [ValidateAntiForgeryToken]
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

    // ---------- helpers ----------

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
    private void AddConcurrencyMessages(Contact input, Contact latest, ReferenceNames names)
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
        Diff(nameof(Contact.Salary), input.Salary, latest.Salary, latest.Salary?.ToString("N2"));
        Diff(nameof(Contact.TeamId), input.TeamId, latest.TeamId, names.Team);
        Diff(nameof(Contact.RoleId), input.RoleId, latest.RoleId, names.Role);
        Diff(nameof(Contact.SubRoleId), input.SubRoleId, latest.SubRoleId, names.SubRole);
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
