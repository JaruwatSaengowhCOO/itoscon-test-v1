using itoscon.Models;
using itoscon.Services;
using Microsoft.EntityFrameworkCore;

namespace itoscon.Data;

// currentUser เป็น optional: ตอนรันจากเว็บ DI ส่งมาให้ ส่วนเครื่องมือ design-time (dotnet ef) จะเป็น null
public class AppDbContext(DbContextOptions<AppDbContext> options, ICurrentUser? currentUser = null) : DbContext(options)
{
    public DbSet<Contact> Contacts => Set<Contact>();
    public DbSet<Division> Divisions => Set<Division>();
    public DbSet<Department> Departments => Set<Department>();
    public DbSet<Team> Teams => Set<Team>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<SubRole> SubRoles => Set<SubRole>();
    public DbSet<SalaryHistory> SalaryHistories => Set<SalaryHistory>();
    public DbSet<LeaveType> LeaveTypes => Set<LeaveType>();
    public DbSet<LeaveRequest> LeaveRequests => Set<LeaveRequest>();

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

            // (3.7) index สำหรับหน้ารายชื่อ: ทุก query มี WHERE IsDeleted = 0 (จาก filter) แล้ว ORDER BY ตามคอลัมน์ที่เลือก
            // ใส่ IsDeleted เป็นคอลัมน์แรก → SQL Server seek ไปที่ IsDeleted = 0 แล้วอ่านตามลำดับที่เรียงไว้แล้ว
            // หยุดได้ทันทีเมื่อครบ TOP(10) ไม่ต้องสแกนทั้งตารางแล้ว sort
            // (index ที่ไม่ unique จะมี Id ซึ่งเป็น clustered key ต่อท้ายให้เอง จึงครอบ ThenBy(c => c.Id) ด้วย)
            e.HasIndex(c => new { c.IsDeleted, c.FirstName, c.LastName });
            e.HasIndex(c => new { c.IsDeleted, c.LastName, c.FirstName });
            e.HasIndex(c => new { c.IsDeleted, c.Salary });
            e.HasOne(c => c.Team).WithMany().HasForeignKey(c => c.TeamId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(c => c.Role).WithMany().HasForeignKey(c => c.RoleId).OnDelete(DeleteBehavior.SetNull);
            // ห้ามลบความสัมพันธ์ที่ยังมีพนักงานใช้อยู่
            e.HasOne(c => c.SubRole).WithMany().HasForeignKey(c => c.SubRoleId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(c => c.Manager).WithMany(c => c.Subordinates).HasForeignKey(c => c.ManagerId).OnDelete(DeleteBehavior.ClientSetNull);
            // ↑ SQL Server ไม่รองรับ ON DELETE SET NULL บน FK ที่อ้างอิงตารางตัวเอง
            //   จึงให้ EF ตั้ง ManagerId = null ฝั่งแอปแทน (ดู ContactsController.DeleteConfirmed)
        });

        // (3.6) ประวัติเงินเดือน: one-to-many จาก Contact
        modelBuilder.Entity<SalaryHistory>(e =>
        {
            e.Property(h => h.OldSalary).HasPrecision(18, 2);
            e.Property(h => h.NewSalary).HasPrecision(18, 2);
            e.Property(h => h.Percent).HasPrecision(9, 2);
            e.Property(h => h.Source).HasMaxLength(20);
            e.Property(h => h.ChangedBy).HasMaxLength(201);
            // ปกติไม่ลบพนักงานจริงแล้ว (soft delete) แต่ถ้าลบจริงก็ลบประวัติตามไปด้วย
            e.HasOne(h => h.Contact).WithMany(c => c.SalaryHistories)
                .HasForeignKey(h => h.ContactId).OnDelete(DeleteBehavior.Cascade);
            // หน้า Details ดึงประวัติของคนเดียวเรียงตามเวลา
            e.HasIndex(h => new { h.ContactId, h.CreatedAt });
            // ซ่อนประวัติของคนที่ถูกลบให้ตรงกับ filter ของ Contact (ไม่งั้น EF เตือนเรื่อง required navigation)
            e.HasQueryFilter(h => !h.Contact.IsDeleted);
        });

        // (C.1) ระบบการลา
        modelBuilder.Entity<LeaveType>(e =>
        {
            e.Property(t => t.Code).HasMaxLength(20);
            e.HasIndex(t => t.Code).IsUnique();
            // ข้อมูลตั้งต้นอยู่ใน migration: ลาป่วย 30, ลากิจ 6, พักร้อน 10 วันทำงาน/ปี
            e.HasData(
                new LeaveType { Id = 1, Code = LeaveTypeCodes.Sick, DaysPerYear = 30 },
                new LeaveType { Id = 2, Code = LeaveTypeCodes.Personal, DaysPerYear = 6 },
                new LeaveType { Id = 3, Code = LeaveTypeCodes.Vacation, DaysPerYear = 10 });
        });

        modelBuilder.Entity<LeaveRequest>(e =>
        {
            e.Property(r => r.Reason).HasMaxLength(500);
            // พนักงานถูกลบแบบ soft delete จึงไม่มีการลบแถวจริง ใบลาเป็นหลักฐานย้อนหลัง → Restrict (ห้ามลบผู้ขอที่ยังมีใบลา)
            e.HasOne(r => r.Requester).WithMany()
                .HasForeignKey(r => r.ContactId).OnDelete(DeleteBehavior.Restrict);
            // FK ที่สองไปตาราง Contacts: SQL Server ไม่ยอมให้มี cascade หลายเส้นทาง จึงไม่ทำอะไรใน DB (NoAction)
            e.HasOne(r => r.Approver).WithMany()
                .HasForeignKey(r => r.ApproverId).OnDelete(DeleteBehavior.NoAction);
            // ลบประเภทการลาที่มีใบลาใช้อยู่ไม่ได้
            e.HasOne(r => r.LeaveType).WithMany()
                .HasForeignKey(r => r.LeaveTypeId).OnDelete(DeleteBehavior.Restrict);

            // (C.2) เช็กวันทับ/สิทธิ์คงเหลือของคนเดียว: WHERE ContactId = @me AND Status IN (...) AND StartDate <= @end ...
            e.HasIndex(r => new { r.ContactId, r.Status, r.StartDate })
                .IncludeProperties(r => new { r.EndDate, r.LeaveTypeId, r.WorkingDays });
            // (C.5) รายงานทั้งบริษัท: ใครลาวันนี้ / วันลาต่อแผนกต่อเดือน กรองด้วย Status + ช่วงวันที่
            e.HasIndex(r => new { r.Status, r.StartDate, r.EndDate })
                .IncludeProperties(r => new { r.ContactId, r.WorkingDays });

            // ซ่อนใบลาของคนที่ถูกลบ ให้ตรงกับ filter ของ Contact (required navigation)
            e.HasQueryFilter(r => !r.Requester.IsDeleted);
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

        // (3.6) ต้องเพิ่มแถวประวัติก่อนวนตั้งเวลา เพื่อให้แถวใหม่ได้ CreatedAt ด้วย
        AddSalaryHistoryEntries();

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

    // ---------- (3.6) บันทึกประวัติเงินเดือนใน SaveChanges เดียวกับการแก้ Contact ----------
    // ทั้ง UPDATE Contacts และ INSERT SalaryHistories อยู่ใน transaction เดียวที่ SaveChanges เปิดให้
    // ถ้าอย่างใดอย่างหนึ่งล้ม จะไม่มีอะไรถูกบันทึกเลย
    private void AddSalaryHistoryEntries()
    {
        var changedBy = currentUser?.Name;

        // ToList() ก่อน เพราะจะ Add แถวใหม่เข้า ChangeTracker ระหว่างวน
        foreach (var entry in ChangeTracker.Entries<Contact>().ToList())
        {
            if (entry.State == EntityState.Added && entry.Entity.Salary is not null)
            {
                // ยังไม่มี Id: ผูกผ่าน navigation แล้ว EF จะเติม ContactId หลัง INSERT Contact ให้เอง
                SalaryHistories.Add(new SalaryHistory
                {
                    Contact = entry.Entity,
                    OldSalary = null,
                    NewSalary = entry.Entity.Salary,
                    Source = SalaryChangeSource.Create,
                    ChangedBy = changedBy
                });
            }
            else if (entry.State == EntityState.Modified)
            {
                var salary = entry.Property(c => c.Salary);
                if (salary.IsModified && salary.OriginalValue != salary.CurrentValue)
                {
                    SalaryHistories.Add(new SalaryHistory
                    {
                        ContactId = entry.Entity.Id,
                        OldSalary = salary.OriginalValue,
                        NewSalary = salary.CurrentValue,
                        Source = SalaryChangeSource.Edit,
                        ChangedBy = changedBy
                    });
                }
            }
        }
    }
}
