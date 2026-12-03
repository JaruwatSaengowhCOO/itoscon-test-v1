namespace itoscon.Models
{
    public class OrganizationViewModel
    {
        public List<Division> Divisions { get; set; } = new();
        public List<Department> Departments { get; set; } = new();
        public List<Role> Roles { get; set; } = new();
        public List<SubRole> SubRoles { get; set; } = new();

        // (2.6) หน้าองค์กรใช้ชุดนี้แทน Roles/SubRoles: มาพร้อมจำนวนพนักงานที่ใช้อยู่ (UsedCount)
        // นับใน query เดียวกับที่ดึงรายการ (หน้า /Roles ยังใช้ Roles/SubRoles เหมือนเดิม)
        public List<RoleStatRow> RoleRows { get; set; } = new();
        public List<SubRoleStatRow> SubRoleRows { get; set; } = new();
    }
}
