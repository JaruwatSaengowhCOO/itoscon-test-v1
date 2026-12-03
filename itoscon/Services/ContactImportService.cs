using System.ComponentModel.DataAnnotations;
using System.Globalization;
using itoscon.Data;
using itoscon.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace itoscon.Services;

// ข้อผิดพลาด 1 จุด: แถวที่เท่าไร (นับแบบ Excel: หัวตาราง = แถว 1), คอลัมน์ไหน, ค่าที่ใส่มา, เหตุผล
public record ImportError(int Row, string Column, string? Value, string Message);

public record ImportResult(int RowCount, int Imported, List<ImportError> Errors)
{
    public bool Success => Errors.Count == 0 && Imported > 0;
}

// (4.8) นำเข้าพนักงานจาก CSV
//   1. ตรวจ "ทุกแถว" ก่อน แล้วรวบรวมข้อผิดพลาดทั้งหมด (ไม่หยุดที่แถวแรกที่ผิด)
//   2. ถ้ามีผิดแม้แต่จุดเดียว → ไม่บันทึกอะไรเลย แสดงรายการแถวที่ผิดพร้อมเหตุผล
//   3. ถ้าผ่านหมด → บันทึกทุกแถวใน transaction เดียว (ล้มกลางทาง = ไม่มีแถวไหนถูกบันทึก)
// query ฐานข้อมูลแบบรวบ (อีเมลทั้งไฟล์ 1 query, ทีม/ตำแหน่ง/ความสัมพันธ์อย่างละ 1 query) ไม่ query ทีละแถว
public class ContactImportService(AppDbContext db, IStaticText t)
{
    public const int MaxRows = 1000;
    public const long MaxFileBytes = 2 * 1024 * 1024;

    // ชื่อคอลัมน์มาตรฐาน + ชื่อไทยที่รับได้ (ไม่สนตัวพิมพ์เล็ก/ใหญ่ ไม่สนลำดับคอลัมน์)
    private static readonly Dictionary<string, string> HeaderAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["FirstName"] = "FirstName", ["ชื่อ"] = "FirstName",
        ["LastName"] = "LastName", ["นามสกุล"] = "LastName",
        ["Phone"] = "Phone", ["เบอร์โทร"] = "Phone",
        ["Email"] = "Email", ["อีเมล"] = "Email",
        ["Password"] = "Password", ["รหัสผ่าน"] = "Password",
        ["Team"] = "Team", ["ทีม"] = "Team",
        ["Role"] = "Role", ["ตำแหน่ง"] = "Role",
        ["SubRole"] = "SubRole", ["ความสัมพันธ์"] = "SubRole",
        ["ManagerEmail"] = "ManagerEmail", ["อีเมลหัวหน้า"] = "ManagerEmail",
        ["Salary"] = "Salary", ["เงินเดือน"] = "Salary",
    };

    public static readonly string[] TemplateHeader =
        ["FirstName", "LastName", "Phone", "Email", "Password", "Team", "Role", "SubRole", "ManagerEmail", "Salary"];

    private static readonly string[] RequiredColumns = ["FirstName", "LastName", "Phone", "Email", "Password"];

    // คอลัมน์ CSV ↔ property ของ Contact (ใช้แปลงชื่อช่องจาก DataAnnotations กลับเป็นชื่อคอลัมน์)
    private static readonly Dictionary<string, string> PropertyToColumn = new()
    {
        [nameof(Contact.FirstName)] = "FirstName",
        [nameof(Contact.LastName)] = "LastName",
        [nameof(Contact.Phone)] = "Phone",
        [nameof(Contact.Email)] = "Email",
        [nameof(Contact.Password)] = "Password",
        [nameof(Contact.Salary)] = "Salary",
    };

    // แถวที่อ่านจากไฟล์ + ผลการตรวจ
    private sealed class Row
    {
        public int Number { get; init; }
        public required Dictionary<string, string> Values { get; init; }
        public string Get(string column) => Values.GetValueOrDefault(column, "").Trim();
        public Contact Contact { get; } = new();
        public string? ManagerEmail { get; set; }
    }

    public async Task<ImportResult> ImportAsync(byte[] fileBytes)
    {
        var errors = new List<ImportError>();
        ImportResult Fail(string message) => new(0, 0, [new ImportError(0, "-", null, message)]);

        if (fileBytes.Length == 0) return Fail(t["import.err.empty"]);
        if (fileBytes.Length > MaxFileBytes) return Fail(t["import.err.tooLarge"]);

        var text = Csv.DecodeUtf8(fileBytes);
        if (text is null) return Fail(t["import.err.notUtf8"]);

        var table = Csv.Parse(text);
        if (table.Count < 2) return Fail(t["import.err.empty"]);

        // ---------- หัวตาราง ----------
        var header = table[0].Select(h => HeaderAliases.GetValueOrDefault(h.Trim(), "")).ToList();
        var missing = RequiredColumns.Where(c => !header.Contains(c)).ToList();
        if (missing.Count > 0) return Fail(string.Format(t["import.err.missingColumns"], string.Join(", ", missing)));
        if (table.Count - 1 > MaxRows) return Fail(string.Format(t["import.err.tooManyRows"], MaxRows));

        var rows = table.Skip(1).Select((cells, i) => new Row
        {
            Number = i + 2, // แถว 1 = หัวตาราง
            Values = header.Select((col, c) => (col, value: c < cells.Count ? cells[c] : ""))
                .Where(x => x.col != "")
                .GroupBy(x => x.col).ToDictionary(g => g.Key, g => g.First().value)
        }).ToList();

        void Error(Row row, string column, string message) =>
            errors.Add(new ImportError(row.Number, column, row.Get(column) is { Length: > 0 } v ? v : null, message));

        // ตำแหน่ง/ความสัมพันธ์: ค้นจากชื่อ (ไม่สนตัวพิมพ์) — ว่าง = ไม่ระบุ
        int? Lookup(Row row, string column, Dictionary<string, List<int>> byName, string notFoundKey)
        {
            var name = row.Get(column);
            if (name.Length == 0) return null;
            if (byName.TryGetValue(name, out var ids)) return ids[0];
            Error(row, column, t[notFoundKey]);
            return null;
        }

        // ---------- ค่าอ้างอิง: โหลดครั้งเดียวทั้งไฟล์ ----------
        var teams = await db.Teams.AsNoTracking()
            .Select(tm => new { tm.Id, tm.Name, Department = tm.Department.Name, Division = tm.Department.Division.Name })
            .ToListAsync();
        var roles = (await db.Roles.AsNoTracking().Select(r => new { r.Id, r.Name }).ToListAsync())
            .GroupBy(r => r.Name.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Select(r => r.Id).ToList(), StringComparer.OrdinalIgnoreCase);
        var subRoles = (await db.SubRoles.AsNoTracking().Select(s => new { s.Id, s.Name }).ToListAsync())
            .GroupBy(s => s.Name.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Select(s => s.Id).ToList(), StringComparer.OrdinalIgnoreCase);

        var fileEmails = rows.Select(r => r.Get("Email")).Where(e => e.Length > 0)
            .Concat(rows.Select(r => r.Get("ManagerEmail")).Where(e => e.Length > 0))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        // collation ของ SQL Server ไม่สนตัวพิมพ์ → เทียบอีเมลแบบไม่สนตัวพิมพ์ใน SQL เลย
        var existing = (await db.Contacts.AsNoTracking()
                .Where(c => EF.Parameter(fileEmails).Contains(c.Email))
                .Select(c => new { c.Id, c.Email })
                .ToListAsync())
            .ToDictionary(c => c.Email, c => c.Id, StringComparer.OrdinalIgnoreCase);

        var firstRowOfEmail = new Dictionary<string, Row>(StringComparer.OrdinalIgnoreCase);

        // ---------- ตรวจทีละแถว ----------
        foreach (var row in rows)
        {
            var c = row.Contact;
            c.FirstName = row.Get("FirstName");
            c.LastName = row.Get("LastName");
            c.Phone = NormalizePhone(row.Get("Phone"));
            c.Email = row.Get("Email");
            c.Password = row.Get("Password");

            var salaryText = row.Get("Salary").Replace(",", "");
            if (salaryText.Length > 0)
            {
                if (decimal.TryParse(salaryText, NumberStyles.Number, CultureInfo.InvariantCulture, out var salary))
                    c.Salary = Math.Round(salary, 2);
                else
                    Error(row, "Salary", t["import.err.salaryNumber"]);
            }

            // กฎเดียวกับฟอร์ม: [LRequired], [LStringLength], [LRegularExpression], [LEmail], [LRange] ใน Contact
            var results = new List<ValidationResult>();
            Validator.TryValidateObject(c, new ValidationContext(c), results, validateAllProperties: true);
            foreach (var r in results)
                foreach (var member in r.MemberNames)
                    if (PropertyToColumn.TryGetValue(member, out var column))
                        Error(row, column, r.ErrorMessage ?? "");

            // อีเมลซ้ำ: ในไฟล์เดียวกัน และกับคนที่มีอยู่แล้ว
            if (c.Email.Length > 0)
            {
                if (firstRowOfEmail.TryGetValue(c.Email, out var first))
                    Error(row, "Email", string.Format(t["import.err.emailDuplicateInFile"], first.Number));
                else
                    firstRowOfEmail[c.Email] = row;

                if (existing.ContainsKey(c.Email))
                    Error(row, "Email", t["err.emailDuplicate"]);
            }

            // ทีม: ใส่ได้ทั้ง "ทีม", "แผนก / ทีม" หรือ "ฝ่าย / แผนก / ทีม" (แบบเดียวกับที่ส่งออก)
            var teamText = row.Get("Team");
            if (teamText.Length > 0)
            {
                var parts = teamText.Split('/', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                var matches = teams.Where(tm =>
                    parts.Length switch
                    {
                        1 => Same(tm.Name, parts[0]),
                        2 => Same(tm.Department, parts[0]) && Same(tm.Name, parts[1]),
                        3 => Same(tm.Division, parts[0]) && Same(tm.Department, parts[1]) && Same(tm.Name, parts[2]),
                        _ => false
                    }).ToList();

                if (matches.Count == 1) c.TeamId = matches[0].Id;
                else if (matches.Count == 0) Error(row, "Team", t["err.teamNotFound"]);
                else Error(row, "Team", t["import.err.teamAmbiguous"]);
            }

            c.RoleId = Lookup(row, "Role", roles, "err.roleNotFound");
            c.SubRoleId = Lookup(row, "SubRole", subRoles, "err.subRoleNotFound");

            // หัวหน้า: คนที่มีอยู่แล้ว หรือคนที่อยู่ในไฟล์เดียวกัน (ตรวจหลังวนครบทุกแถว)
            var managerEmail = row.Get("ManagerEmail");
            if (managerEmail.Length > 0)
            {
                if (string.Equals(managerEmail, c.Email, StringComparison.OrdinalIgnoreCase))
                    Error(row, "ManagerEmail", t["err.managerSelf"]);
                else
                    row.ManagerEmail = managerEmail;
            }
        }

        // ---------- หัวหน้า: มีจริงไหม และวนลูปกันเองในไฟล์ไหม ----------
        foreach (var row in rows.Where(r => r.ManagerEmail is not null))
        {
            if (!firstRowOfEmail.ContainsKey(row.ManagerEmail!) && !existing.ContainsKey(row.ManagerEmail!))
                Error(row, "ManagerEmail", t["err.managerNotFound"]);
        }

        // คนใหม่ชี้หากันเองได้เท่านั้น (คนเดิมใน DB ไม่มีทางชี้มาหาคนใหม่) → ตรวจเฉพาะในไฟล์
        // ใช้เลขแถวติดลบเป็น id ชั่วคราว แล้วให้ ManagerChain ตัดสินแบบเดียวกับหน้าแก้ไข
        int? FileManagerOf(int tempId)
        {
            var row = rows[-tempId - 2];
            return row.ManagerEmail is not null && firstRowOfEmail.TryGetValue(row.ManagerEmail, out var m) ? -m.Number : null;
        }
        foreach (var row in rows.Where(r => r.ManagerEmail is not null && firstRowOfEmail.ContainsKey(r.ManagerEmail)))
        {
            if (ManagerChain.CreatesCycle(-row.Number, FileManagerOf(-row.Number), FileManagerOf))
                Error(row, "ManagerEmail", t["err.managerLoop"]);
        }

        if (errors.Count > 0)
            return new ImportResult(rows.Count, 0, errors.OrderBy(e => e.Row).ToList());

        // ---------- ผ่านทุกแถว: hash รหัสผ่าน แล้วบันทึกใน transaction เดียว ----------
        // PBKDF2 ตั้งใจให้ช้า (~50–100ms/ครั้ง) จึง hash แบบขนานตามจำนวน CPU
        var hasher = new PasswordHasher<Contact>();
        Parallel.ForEach(rows, row => row.Contact.Password = hasher.HashPassword(row.Contact, row.Contact.Password));

        foreach (var row in rows.Where(r => r.ManagerEmail is not null))
        {
            if (firstRowOfEmail.TryGetValue(row.ManagerEmail!, out var managerRow))
                row.Contact.Manager = managerRow.Contact; // คนในไฟล์: ผูกด้วย navigation (ยังไม่มี Id)
            else
                row.Contact.ManagerId = existing[row.ManagerEmail!];
        }

        try
        {
            // EnableRetryOnFailure: transaction ที่เปิดเองต้องอยู่ใน execution strategy (ดู 3.5)
            var strategy = db.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear(); // ถ้า retry รอบใหม่ เริ่มจากศูนย์
                await using var tx = await db.Database.BeginTransactionAsync();
                db.Contacts.AddRange(rows.Select(r => r.Contact));
                await db.SaveChangesAsync(); // INSERT ทุกคน + ประวัติเงินเดือน (3.6) — EF เรียงหัวหน้าก่อนลูกน้องให้เอง
                await tx.CommitAsync();
            });
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, ContactService.EmailIndex))
        {
            // มีคนเพิ่มอีเมลเดียวกันระหว่างที่เรากำลังนำเข้า: transaction ถูก rollback ทั้งก้อน
            return new ImportResult(rows.Count, 0, [new ImportError(0, "Email", null, t["import.err.emailRace"])]);
        }

        return new ImportResult(rows.Count, rows.Count, []);
    }

    // Excel มักตัด 0 หน้าเบอร์โทรทิ้ง (081... → 81...) และผู้ใช้อาจใส่ขีด/ช่องว่าง
    public static string NormalizePhone(string phone)
    {
        var digits = new string(phone.Where(ch => !char.IsWhiteSpace(ch) && ch != '-').ToArray());
        return digits.Length is 8 or 9 && digits.All(char.IsDigit) && digits[0] != '0' ? "0" + digits : digits;
    }

    private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    // ไฟล์ตัวอย่างให้ดาวน์โหลด (มี BOM เปิดใน Excel ได้เลย)
    public static byte[] BuildTemplate() => Csv.Build(
    [
        TemplateHeader,
        ["สมชาย", "ใจดี", "0812345678", "somchai@example.com", "Change@123", "ทีมตัวอย่าง", "", "", "", "30000"],
    ]);
}
