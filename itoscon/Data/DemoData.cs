using System.Diagnostics;
using itoscon.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace itoscon.Data;

// (3.7) ข้อมูลทดสอบจำนวนมาก + วัดเวลา query (เรียกจาก command line ดู Program.cs)
//   dotnet run --project itoscon -- --seed-demo 10000
//   dotnet run --project itoscon -- --benchmark
//   dotnet run --project itoscon -- --remove-demo
// ข้อมูลทดสอบทุกคนใช้อีเมล @demo.itoscon.local และโครงสร้างองค์กรขึ้นต้นด้วย [Demo] ลบทิ้งได้ทั้งหมด
public static class DemoData
{
    public const string EmailDomain = "@demo.itoscon.local";
    private const string OrgPrefix = "[Demo] ";
    public const string DemoPassword = "Demo@1234";

    private static readonly string[] FirstNames =
    [
        "สมชาย", "สมศรี", "สมหญิง", "วิชัย", "สุดา", "ประเสริฐ", "อรุณี", "กิตติ", "นภา", "ธีระ",
        "พิมพ์ชนก", "ณัฐพล", "ศิริพร", "อนุชา", "ปิยะ", "วรรณา", "ชัยวัฒน์", "จิราพร", "ธนากร", "มาลี",
        "John", "Mary", "David", "Sarah", "Michael", "Emma", "James", "Olivia", "Daniel", "Sophia"
    ];

    private static readonly string[] LastNames =
    [
        "ใจดี", "รักไทย", "สุขสันต์", "มั่นคง", "ศรีสุข", "แก้วมณี", "ทองดี", "บุญมา", "พงษ์ไพบูลย์", "วงศ์สวัสดิ์",
        "จันทร์เพ็ญ", "เจริญผล", "ศักดิ์สิทธิ์", "อินทร์แก้ว", "ประเสริฐวงศ์",
        "Smith", "Johnson", "Brown", "Taylor", "Wilson", "Clark", "Lewis", "Walker", "Hall", "Young"
    ];

    public static async Task SeedAsync(AppDbContext db, int count)
    {
        if (await db.Contacts.IgnoreQueryFilters().AnyAsync(c => c.Email.EndsWith(EmailDomain)))
        {
            Console.WriteLine("มีข้อมูลทดสอบอยู่แล้ว รัน --remove-demo ก่อนถ้าต้องการสร้างใหม่");
            return;
        }

        var sw = Stopwatch.StartNew();
        var rnd = new Random(42); // seed คงที่ ได้ข้อมูลชุดเดิมทุกครั้ง

        var teamIds = await EnsureOrgAsync(db);
        var roleIds = await db.Roles.AsNoTracking().Select(r => r.Id).ToListAsync();

        // hash รหัสผ่านครั้งเดียวแล้วใช้ซ้ำ (PBKDF2 ช้าโดยตั้งใจ hash 10,000 ครั้งจะใช้หลายนาที)
        var passwordHash = new PasswordHasher<Contact>().HashPassword(new Contact(), DemoPassword);

        // สายบังคับบัญชา 3 ชั้น: ผู้บริหาร 1% → หัวหน้า 9% → พนักงานที่เหลือ
        var topCount = Math.Max(1, count / 100);
        var midCount = Math.Max(1, count * 9 / 100);
        var restCount = Math.Max(0, count - topCount - midCount);

        // ปิด auto DetectChanges ตอน Add จำนวนมาก (ไม่งั้นทุก Add จะสแกนทุกแถวที่ติดตามอยู่ = ช้าแบบ O(n²))
        db.ChangeTracker.AutoDetectChangesEnabled = false;
        try
        {
            var number = 0;
            var top = await InsertAsync(db, topCount, _ => null);
            var mid = await InsertAsync(db, midCount, _ => top[rnd.Next(top.Count)]);
            await InsertAsync(db, restCount, _ => mid[rnd.Next(mid.Count)]);

            async Task<List<int>> InsertAsync(AppDbContext ctx, int n, Func<int, int?> managerOf)
            {
                var ids = new List<int>(n);
                const int batchSize = 1000;
                for (var start = 0; start < n; start += batchSize)
                {
                    var batch = new List<Contact>();
                    for (var i = start; i < Math.Min(n, start + batchSize); i++)
                    {
                        number++;
                        batch.Add(new Contact
                        {
                            FirstName = FirstNames[rnd.Next(FirstNames.Length)],
                            LastName = LastNames[rnd.Next(LastNames.Length)],
                            Phone = "08" + number.ToString("00000000"),
                            Email = $"demo{number:00000}{EmailDomain}",
                            Password = passwordHash,
                            TeamId = teamIds[rnd.Next(teamIds.Count)],
                            RoleId = roleIds.Count == 0 || rnd.Next(4) == 0 ? null : roleIds[rnd.Next(roleIds.Count)],
                            ManagerId = managerOf(i),
                            Salary = rnd.Next(20) == 0 ? null : rnd.Next(150, 1500) * 100m
                        });
                    }
                    ctx.Contacts.AddRange(batch);
                    await ctx.SaveChangesAsync();          // EF แบ่ง INSERT เป็น batch ให้เอง
                    ids.AddRange(batch.Select(c => c.Id)); // Id ถูกเติมหลัง INSERT
                    ctx.ChangeTracker.Clear();             // ไม่เก็บของเก่าไว้ใน tracker ให้บวมไปเรื่อย ๆ
                    Console.Write($"\r  เพิ่มแล้ว {number:N0} / {count:N0}");
                }
                return ids;
            }
        }
        finally
        {
            db.ChangeTracker.AutoDetectChangesEnabled = true;
        }

        Console.WriteLine($"\nสร้างข้อมูลทดสอบ {count:N0} คน ใช้เวลา {sw.Elapsed.TotalSeconds:N1} วินาที (รหัสผ่านทุกคน: {DemoPassword})");
    }

    // ใช้ทีมที่มีอยู่ ถ้ามีน้อยกว่า 5 ทีมให้สร้างโครงสร้าง [Demo] 3 ฝ่าย x 3 แผนก x 3 ทีมเพิ่ม
    private static async Task<List<int>> EnsureOrgAsync(AppDbContext db)
    {
        var teamIds = await db.Teams.AsNoTracking().Select(t => t.Id).ToListAsync();
        if (teamIds.Count >= 5) return teamIds;

        string[] divisions = ["Technology", "Operations", "Sales"];
        foreach (var dv in divisions)
        {
            var division = new Division { Name = OrgPrefix + dv };
            for (var d = 1; d <= 3; d++)
            {
                var department = new Department { Name = $"{OrgPrefix}{dv} Dept {d}" };
                for (var t = 1; t <= 3; t++)
                    department.Teams.Add(new Team { Name = $"{OrgPrefix}{dv} {d}.{t}" });
                division.Departments.Add(department);
            }
            db.Divisions.Add(division);
        }
        if (!await db.Roles.AnyAsync())
        {
            db.Roles.AddRange(new Role { Name = OrgPrefix + "Developer" }, new Role { Name = OrgPrefix + "Analyst" },
                new Role { Name = OrgPrefix + "Manager" });
        }
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return await db.Teams.AsNoTracking().Select(t => t.Id).ToListAsync();
    }

    public static async Task RemoveAsync(AppDbContext db)
    {
        var demo = db.Contacts.IgnoreQueryFilters().Where(c => c.Email.EndsWith(EmailDomain));

        // ปลดหัวหน้าก่อน: FK ManagerId เป็น NO ACTION (SQL Server ไม่ให้ SET NULL บน self-reference)
        await db.Contacts.IgnoreQueryFilters()
            .Where(c => c.Manager != null && c.Manager.Email.EndsWith(EmailDomain))
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.ManagerId, (int?)null));
        // (capstone) ใบลาอ้างถึงผู้ขอ/ผู้อนุมัติด้วย FK แบบ NO ACTION → ลบใบลาที่เกี่ยวกับคน demo ก่อน
        await db.LeaveRequests.IgnoreQueryFilters()
            .Where(r => r.Requester.Email.EndsWith(EmailDomain)
                        || (r.Approver != null && r.Approver.Email.EndsWith(EmailDomain)))
            .ExecuteDeleteAsync();
        var removed = await demo.ExecuteDeleteAsync(); // SalaryHistories ลบตาม (ON DELETE CASCADE)

        // โครงสร้าง [Demo] ที่ไม่มีคนเหลือแล้ว (ลูกก่อนพ่อ)
        await db.Teams.Where(t => t.Name.StartsWith(OrgPrefix) && !db.Contacts.IgnoreQueryFilters().Any(c => c.TeamId == t.Id))
            .ExecuteDeleteAsync();
        await db.Departments.Where(d => d.Name.StartsWith(OrgPrefix) && !d.Teams.Any()).ExecuteDeleteAsync();
        await db.Divisions.Where(d => d.Name.StartsWith(OrgPrefix) && !d.Departments.Any()).ExecuteDeleteAsync();
        await db.Roles.Where(r => r.Name.StartsWith(OrgPrefix) && !db.Contacts.IgnoreQueryFilters().Any(c => c.RoleId == r.Id))
            .ExecuteDeleteAsync();

        Console.WriteLine($"ลบข้อมูลทดสอบ {removed:N0} คนแล้ว");
    }

    // วัดเวลา: ติดตาม (tracking) vs AsNoTracking และ query หน้ารายชื่อ
    // รันก่อนและหลัง migration AddContactSearchIndexes เพื่อเทียบผลของ index
    public static async Task BenchmarkAsync(AppDbContext db)
    {
        var total = await db.Contacts.CountAsync();
        Console.WriteLine($"พนักงานในระบบ (ไม่นับที่ถูกลบ): {total:N0} คน — แต่ละรายการรัน 5 รอบ แสดงค่ากลาง (median)\n");

        await MeasureAsync("โหลดทุกคนเป็น entity แบบ tracking", async () =>
        {
            db.ChangeTracker.Clear();
            var list = await db.Contacts.ToListAsync();
            return $"{list.Count:N0} แถว, ติดตามอยู่ {db.ChangeTracker.Entries().Count():N0} entity";
        });

        await MeasureAsync("โหลดทุกคนเป็น entity แบบ AsNoTracking", async () =>
        {
            db.ChangeTracker.Clear();
            var list = await db.Contacts.AsNoTracking().ToListAsync();
            return $"{list.Count:N0} แถว, ติดตามอยู่ {db.ChangeTracker.Entries().Count():N0} entity";
        });

        await MeasureAsync("หน้ารายชื่อ: เรียงชื่อ หน้า 1 (TOP 10)", async () =>
        {
            var rows = await db.Contacts.AsNoTracking()
                .OrderBy(c => c.FirstName).ThenBy(c => c.LastName).ThenBy(c => c.Id)
                .Select(c => new { c.Id, c.FirstName, c.LastName, Team = c.Team == null ? null : c.Team.Name })
                .Take(10).ToListAsync();
            return $"{rows.Count} แถว";
        });

        await MeasureAsync("หน้ารายชื่อ: เรียงนามสกุล หน้า 200 (Skip 1990)", async () =>
        {
            var rows = await db.Contacts.AsNoTracking()
                .OrderBy(c => c.LastName).ThenBy(c => c.FirstName).ThenBy(c => c.Id)
                .Select(c => new { c.Id, c.FirstName, c.LastName })
                .Skip(1990).Take(10).ToListAsync();
            return $"{rows.Count} แถว";
        });

        await MeasureAsync("หน้ารายชื่อ: เงินเดือนมาก→น้อย หน้า 1", async () =>
        {
            var rows = await db.Contacts.AsNoTracking()
                .OrderByDescending(c => c.Salary).ThenBy(c => c.Id)
                .Select(c => new { c.Id, c.Salary })
                .Take(10).ToListAsync();
            return $"{rows.Count} แถว";
        });

        await MeasureAsync("ค้นหาชื่อขึ้นต้น 'สม' (StartsWith = LIKE 'สม%')", async () =>
        {
            var n = await db.Contacts.CountAsync(c => c.FirstName.StartsWith("สม"));
            return $"{n:N0} คน";
        });

        await MeasureAsync("ค้นหาคำว่า 'ใจ' ตรงไหนก็ได้ (Contains = LIKE '%ใจ%')", async () =>
        {
            var n = await db.Contacts.CountAsync(c => c.FirstName.Contains("ใจ") || c.LastName.Contains("ใจ"));
            return $"{n:N0} คน";
        });

        await MeasureAsync("login: หาอีเมล (IX_Contacts_Email)", async () =>
        {
            var c = await db.Contacts.AsNoTracking().FirstOrDefaultAsync(x => x.Email == "demo05000" + EmailDomain);
            return c is null ? "ไม่พบ" : "พบ";
        });
    }

    private static async Task MeasureAsync(string name, Func<Task<string>> run)
    {
        await run(); // รอบอุ่นเครื่อง: ไม่นับ (EF compile query, SQL Server cache plan/ข้อมูล)
        var times = new List<double>();
        var info = "";
        for (var i = 0; i < 5; i++)
        {
            var sw = Stopwatch.StartNew();
            info = await run();
            times.Add(sw.Elapsed.TotalMilliseconds);
        }
        times.Sort();
        Console.WriteLine($"{name,-55} {times[2],9:N1} ms   ({info})");
    }
}
