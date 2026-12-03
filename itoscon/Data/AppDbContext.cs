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
            // (3.3) นับเฉพาะคนที่ยังไม่ถูกลบ: คนที่ถูกลบไปแล้วไม่กันอีเมลนี้ให้คนใหม่ใช้ (filtered unique index)
            e.HasIndex(c => c.Email).IsUnique().HasFilter("[IsDeleted] = 0");

            // (3.3) ทุก query ของ Contacts จะได้ WHERE IsDeleted = 0 อัตโนมัติ
            // ใช้ IgnoreQueryFilters() เมื่อต้องการเห็นคนที่ถูกลบ (หน้ากู้คืน)
            // ข้อควรระวัง: SQL ดิบ (SqlQuery / FromSql ที่ไม่ได้เริ่มจาก DbSet) ไม่ได้ filter ให้ ต้องเขียน IsDeleted = 0 เอง
            e.HasQueryFilter(c => !c.IsDeleted);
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

        // (3.2) ทุกตารางที่เป็น IAuditable: ค่า default ฝั่ง DB ใช้ตอน migration เติมให้แถวเดิม
        // และเป็นค่าสำรองถ้ามีการ INSERT ด้วย SQL ดิบ (ปกติ SaveChanges ตั้งค่าให้เองแล้ว)
        foreach (var entityType in modelBuilder.Model.GetEntityTypes()
                     .Where(et => typeof(IAuditable).IsAssignableFrom(et.ClrType)))
        {
            var entity = modelBuilder.Entity(entityType.ClrType);
            entity.Property(nameof(IAuditable.CreatedAt)).HasDefaultValueSql("SYSUTCDATETIME()");
            entity.Property(nameof(IAuditable.UpdatedAt)).HasDefaultValueSql("SYSUTCDATETIME()");
        }
    }

    // ---------- (3.2) ตั้ง CreatedAt / UpdatedAt อัตโนมัติ ----------
    // override เฉพาะ overload ที่มี acceptAllChangesOnSuccess เพราะ SaveChanges() / SaveChangesAsync()
    // แบบไม่มีพารามิเตอร์จะเรียกตัวนี้ต่ออยู่แล้ว

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        OnBeforeSaving();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        OnBeforeSaving();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void OnBeforeSaving()
    {
        var now = DateTime.UtcNow;

        // Entries() เรียก DetectChanges ให้ก่อน จึงเห็นแถวที่ถูกแก้ค่าแล้วเป็นสถานะ Modified
        foreach (var entry in ChangeTracker.Entries<IAuditable>())
        {
            switch (entry.State)
            {
                case EntityState.Added:
                    entry.Entity.CreatedAt = now;
                    entry.Entity.UpdatedAt = now;
                    break;
                case EntityState.Modified:
                    entry.Entity.UpdatedAt = now;
                    entry.Property(e => e.CreatedAt).IsModified = false; // ห้ามเขียนทับเวลาสร้าง
                    break;
            }
        }
    }
}
