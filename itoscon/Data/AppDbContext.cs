using itoscon.Models;
using Microsoft.EntityFrameworkCore;

namespace itoscon.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Contact> Contacts => Set<Contact>();
    public DbSet<Division> Divisions => Set<Division>();
    public DbSet<Department> Departments => Set<Department>();
    public DbSet<Team> Teams => Set<Team>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<SubRole> SubRoles => Set<SubRole>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Contact>(e =>
        {
            e.Property(c => c.Salary).HasPrecision(18, 2);
            // เก็บ hash ของรหัสผ่าน (ยาวกว่ารหัสผ่านดิบ) จึงไม่ใช้ความยาวจาก [StringLength] ของฟอร์ม
            e.Property(c => c.Password).HasMaxLength(256);
            // (3.1) อีเมลห้ามซ้ำที่ระดับฐานข้อมูล — กันกรณี 2 request ผ่านการเช็คใน controller พร้อมกัน
            // collation ของ SQL Server ปกติไม่สนตัวพิมพ์เล็ก/ใหญ่ จึงกัน A@x.com กับ a@x.com ด้วย
            e.HasIndex(c => c.Email).IsUnique();
            e.HasOne(c => c.Team).WithMany().HasForeignKey(c => c.TeamId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(c => c.Role).WithMany().HasForeignKey(c => c.RoleId).OnDelete(DeleteBehavior.SetNull);
            // ห้ามลบความสัมพันธ์ที่ยังมีพนักงานใช้อยู่
            e.HasOne(c => c.SubRole).WithMany().HasForeignKey(c => c.SubRoleId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(c => c.Manager).WithMany(c => c.Subordinates).HasForeignKey(c => c.ManagerId).OnDelete(DeleteBehavior.ClientSetNull);
            // ↑ SQL Server ไม่รองรับ ON DELETE SET NULL บน FK ที่อ้างอิงตารางตัวเอง
            //   จึงให้ EF ตั้ง ManagerId = null ฝั่งแอปแทน (ดู ContactsController.DeleteConfirmed)
        });

        // ลบฝ่าย/แผนกที่ยังมีแผนก/ทีมอยู่ไม่ได้
        modelBuilder.Entity<Department>()
            .HasOne(d => d.Division).WithMany(d => d.Departments)
            .HasForeignKey(d => d.DivisionId).OnDelete(DeleteBehavior.Restrict);

        // ลบบทบาทแล้ว SubRole ที่ผูกอยู่จะกลับเป็นไม่ผูกบทบาท (null)
        modelBuilder.Entity<SubRole>()
            .HasOne(s => s.Role).WithMany(r => r.SubRoles)
            .HasForeignKey(s => s.RoleId).OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<Team>()
            .HasOne(t => t.Department).WithMany(d => d.Teams)
            .HasForeignKey(t => t.DepartmentId).OnDelete(DeleteBehavior.Restrict);
    }
}
