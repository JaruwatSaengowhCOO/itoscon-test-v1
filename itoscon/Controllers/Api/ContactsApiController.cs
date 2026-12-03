using itoscon.Models;
using itoscon.Models.Api;
using itoscon.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace itoscon.Controllers.Api;

// (4.9) Web API อ่านอย่างเดียว: GET /api/contacts (แบ่งหน้า/ค้นหา) และ GET /api/contacts/{id}
// ใช้ ContactService ตัวเดียวกับหน้าเว็บ → ตัวกรอง/การเรียง/สิทธิ์เห็นเงินเดือน (4.2) เหมือนกันทุกประการ
// ยืนยันตัวตนด้วย cookie เดียวกับหน้าเว็บ (ยังไม่ login ได้ 401, ไม่ redirect ไปหน้า Login)
// เอกสาร OpenAPI: /openapi/v1.json
[ApiController]
[Route("api/contacts")]
[Authorize]
[Produces("application/json")]
[Tags("Contacts")]
public class ContactsApiController(ContactService contacts) : ControllerBase
{
    [HttpGet]
    [EndpointSummary("รายชื่อพนักงาน แบ่งหน้า/ค้นหา/กรอง/เรียง")]
    [EndpointDescription("เงินเดือนของคนที่ไม่มีสิทธิ์เห็นจะเป็น null และ salaryVisible = false (Admin เห็นทุกคน, คนทั่วไปเห็นของตัวเองและลูกน้อง)")]
    [ProducesResponseType<PagedResult<ContactDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<PagedResult<ContactDto>>> List([FromQuery] ContactQuery query)
    {
        var filter = new ContactFilter(query.Search?.Trim(), query.DivisionId, query.DepartmentId,
            query.TeamId, query.RoleId, query.Sort, query.Desc);
        var page = await contacts.GetPageAsync(filter, query.Page, query.PageSize, await ScopeAsync());

        return new PagedResult<ContactDto>(
            page.Items.Select(ToDto).ToList(), page.Page, page.PageSize, page.TotalCount, page.TotalPages);
    }

    [HttpGet("{id:int}")]
    [EndpointSummary("ข้อมูลพนักงาน 1 คน")]
    [ProducesResponseType<ContactDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ContactDto>> Get(int id)
    {
        var item = await contacts.GetListItemAsync(id, await ScopeAsync());
        return item is null ? NotFound() : ToDto(item);
    }

    private Task<SalaryScope> ScopeAsync() => contacts.GetSalaryScopeAsync(User.UserId(), User.IsAdmin());

    private static ContactDto ToDto(ContactListItem c) => new(
        c.Id, c.FirstName, c.LastName, c.Email, c.Phone,
        c.DivisionName, c.DepartmentName, c.TeamName, c.RoleName, c.SubRoleName, c.ManagerName,
        c.CanSeeSalary ? c.Salary : null, c.CanSeeSalary);
}
