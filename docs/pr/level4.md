# ระดับ 4 — Security, Testing, MVC, Web API, DevOps

Branch: `feature/level4` (ต่อจาก `feature/3.7-no-tracking-perf`) — 1 commit ต่อ 1 ข้อ
ลำดับ commit: 4.6 → 4.1 → 4.2 → 4.3 → 4.7 → 4.8 → 4.9 → 4.10 → test (4.4/4.5/4.6)
(ทำ 4.6 ก่อน เพราะเป็นการย้ายโค้ดทั้ง ContactsController ข้ออื่นจะได้ต่อบน service ไม่ต้องแก้ซ้ำ 2 รอบ)

## สรุปสิทธิ์หลังระดับ 4

| การกระทำ | Admin | คนทั่วไป |
|---|---|---|
| ดูรายชื่อ / รายละเอียด / ผังองค์กร / Dashboard | ✓ | ✓ |
| เพิ่มพนักงาน | ✓ | ✓ (ตั้งเงินเดือน/Admin ไม่ได้) |
| แก้ไขพนักงาน | ✓ ทุกช่อง | ✓ ยกเว้น เงินเดือน, หัวหน้า, รหัสผ่าน, สิทธิ์ Admin — และแก้บัญชี Admin ไม่ได้ |
| ลบ / กู้คืน / ดูคนที่ถูกลบ | ✓ | ✗ 403 |
| หน้าองค์กร, ตำแหน่ง, เครื่องมือแบบกลุ่ม | ✓ | ✗ 403 |
| รายงานเงินเดือน, Top 5 | ✓ | ✗ 403 |
| เห็นเงินเดือน | ทุกคน | ตัวเอง + ลูกน้องทั้งสาย |
| ส่งออก CSV / API | ✓ | ✓ (เงินเดือนถูกซ่อนตามสิทธิ์) |
| นำเข้า CSV | ✓ | ✗ 403 |
| เปลี่ยนรหัสผ่านตัวเอง | ✓ | ✓ |

ทำไมคนทั่วไปแก้ "หัวหน้า" ไม่ได้: ถ้าตั้งตัวเองเป็นหัวหน้าของใครก็ได้ จะเห็นเงินเดือนคนนั้นทันที (ข้ามข้อ 4.2)
ทำไมตั้งรหัสผ่านให้คนอื่นไม่ได้: คนทั่วไปจะตั้งรหัสของ Admin แล้ว login เป็น Admin ได้

---

## 4.1 แยกสิทธิ์ Admin / User
- `Contact.IsAdmin` + migration `AddContactIsAdmin` (ตั้งคนแรกที่ยังไม่ถูกลบเป็น Admin)
- login ใส่ `ClaimTypes.Role = "Admin"`; `AddPolicy("Admin", RequireRole("Admin"))`
- `[Authorize(Policy = Policies.Admin)]`: `OrganizationController`, `RolesController`, `BulkController`,
  `Contacts/Delete`, `Deleted`, `Restore`, `Import`, `Unlock`, `Reports/Salary`, `Reports/TopEarners`
- `ActiveUserCheck` (ทุก 5 นาที) อัปเดต role ใน cookie ถ้ามีการเพิ่ม/ถอนสิทธิ์ — มีผลโดยไม่ต้อง login ใหม่
- กันพลาด: ห้ามถอนสิทธิ์ตัวเอง, ต้องเหลือ Admin ≥ 1 คน, `DbInitializer` ตั้งบัญชีตาม `InitialAdmin:Email` เป็น Admin ทุกครั้งที่เริ่มโปรแกรม
- หน้า 403 `/Authent/AccessDenied` (เดิมส่งกลับหน้า Login ซึ่งเด้งไปหน้ารายชื่อ ผู้ใช้ไม่รู้ว่าทำไม)
- ซ่อนเมนู/ปุ่มของ Admin เพื่อความสะดวก — สิทธิ์จริงตรวจที่ controller เสมอ (มี integration test ยิงตรงพร้อม token ที่ถูกต้อง)

## 4.2 เงินเดือน: เห็นแค่ของตัวเองและลูกน้อง (กรองใน query)
- `ContactService.GetSalaryScopeAsync`: Admin = ทุกคน, คนทั่วไป = recursive CTE หาตัวเอง + ลูกน้องทั้งสายใน query เดียว
- รายชื่อ/API/CSV: `CASE WHEN Id IN (OPENJSON(@visible)) THEN Salary END` — เงินเดือนที่ไม่มีสิทธิ์ไม่ออกจาก SQL Server เลย
  (`EF.Parameter(list)` ส่งรายการเป็น JSON 1 พารามิเตอร์ ไม่ชนเพดาน 2,100 พารามิเตอร์ถ้าลูกน้องเยอะ)
- หน้ารายละเอียดที่ไม่มีสิทธิ์: EF ไม่ใส่คอลัมน์ Salary ใน SELECT เลย และไม่ query ประวัติเงินเดือน
- ปิดช่องรั่วที่ "ไม่ใช่การแสดงผล":
  - เรียงตามเงินเดือน → เรียงด้วยค่าที่ซ่อนแล้ว (ไม่งั้นลำดับแถวบอกได้ว่าใครได้มากกว่า)
  - ค้นหาด้วยตัวเลข → จับคู่เฉพาะเงินเดือนที่มีสิทธิ์เห็น (ไม่งั้นค้น "100000" แล้วรู้ว่าใครได้เท่านี้)
  - ข้อความแจ้งแก้ทับกัน (3.4) ไม่บอกเงินเดือนล่าสุดกับคนที่ไม่มีสิทธิ์

```sql
-- คนทั่วไป เรียงตามเงินเดือน (ToQueryString)
SELECT TOP(@p) [c].[Id], ..., CASE WHEN [c].[Id] IN (SELECT [v].[value] FROM OPENJSON(@visible) WITH ([value] int '$') AS [v])
                                   THEN [c].[Salary] END AS [Salary], ...
FROM [Contacts] AS [c]
WHERE [c].[IsDeleted] = CAST(0 AS bit)
ORDER BY CASE WHEN [c].[Id] IN (...OPENJSON(@visible)...) THEN [c].[Salary] END DESC, [c].[Id]
```

## 4.3 เปลี่ยนรหัสผ่าน + ล็อกบัญชี (ต่อบัญชี)
- `AccountService`: ผิดครบ 5 ครั้งติดกัน → `LockoutEnd = now + 15 นาที`; ระหว่างล็อกไม่ตรวจรหัสเลย; สำเร็จ → นับใหม่
- นับด้วย SQL ไม่ใช่ C# → ยิงพร้อมกันก็ไม่นับตกหล่น (มี test 5 request พร้อมกัน)
  ```sql
  UPDATE [c] SET [c].[AccessFailedCount] = [c].[AccessFailedCount] + 1 FROM [Contacts] AS [c] WHERE ... [c].[Id] = 5
  UPDATE [c] SET [c].[LockoutEnd] = @p, [c].[AccessFailedCount] = @p1 FROM [Contacts] AS [c] WHERE ... AND [c].[AccessFailedCount] >= 5
  ```
- อีเมลที่ไม่มีในระบบก็ hash เทียบเหมือนกัน → เวลาตอบใกล้เคียงกัน เดาอีเมลจากเวลาไม่ได้
- `/Authent/ChangePassword`: ต้องใส่รหัสเดิม (ผิดนับรวมในการล็อก — กันคนแอบใช้เครื่องที่ login ค้าง), ล็อกแล้วออกจากระบบทันที
- Admin เห็นสถานะล็อกในหน้ารายละเอียดและกดปลดล็อกได้; Admin ตั้งรหัสใหม่ให้ = ปลดล็อก
- `TimeProvider` ฉีดผ่าน DI → test เลื่อนเวลา 15 นาทีได้ทันที
- rate limit ต่อ IP เดิม (5 ครั้ง/15 นาที) ปรับเป็นค่าตั้งได้ `Security:LoginAttemptsPerIp` ค่าเริ่มต้น 20
  เพราะตอนนี้มีล็อกต่อบัญชีแล้ว และคนในออฟฟิศเดียวกันมักใช้ IP เดียว

## 4.4 / 4.5 / 4.6 Test — `itoscon.Tests`
```bash
dotnet test                     # ทั้งหมด (ต้องเปิด Docker สำหรับ Testcontainers)
dotnet test --filter "FullyQualifiedName~Unit"   # เฉพาะ unit test ไม่ต้องใช้ Docker
```
| โฟลเดอร์ | ใช้ DB | ครอบคลุม |
|---|---|---|
| `Unit/` | ✗ | validation ของ Contact (ทุกช่อง), หัวหน้าวนลูป 9 กรณี, CSV (BOM, escape, formula, parse), เบอร์โทร |
| `Services/` | SQL Server จริง | ContactService 16 กรณี, AccountService 7, ContactImportService 6 |
| `Integration/` | SQL Server จริง + เว็บทั้งระบบ | login/ล็อก, เพิ่มผ่านฟอร์ม + antiforgery, ลบ, **ลบหัวหน้าแล้วลูกน้องไม่มีหัวหน้า**, คนทั่วไปเปิดหน้า Admin 6 หน้าได้ 403 และลบไม่ได้แม้มี token, API 401/400/ซ่อนเงินเดือน, OpenAPI, CSV BOM, /health |

- `SqlServerFixture` เปิด container SQL Server 2022 ครั้งเดียว แต่ละ test สร้างฐานข้อมูลใหม่ด้วย migration จริง (ทดสอบ migration ไปในตัว)
- integration test ส่งฟอร์มแบบเบราว์เซอร์จริง: เปิดหน้า → ดึง antiforgery token → POST

## 4.6 ContactService
- query/บันทึกทั้งหมดของพนักงานย้ายจาก `ContactsController` ไป `Services/ContactService.cs` (Scoped)
- controller เหลือแค่ ModelState / TempData / View; API และ CSV ใช้ service ตัวเดียวกัน → พฤติกรรมตรงกันทุกช่องทาง
- เช็กวนลูปใช้ recursive CTE query เดียว (เดิมถาม DB ทีละชั้น) + `ManagerChain` ฟังก์ชันล้วนที่ unit test ได้

## 4.7 ส่งออก CSV
- ปุ่ม "ส่งออก CSV" ในหน้ารายชื่อ ใช้ตัวกรอง/การเรียงที่เห็นอยู่ → `/Contacts/Export?...`
- UTF-8 **มี BOM** (EF BB BF) ให้ Excel รู้ว่าเป็น UTF-8 — ไม่มี BOM Excel จะเปิดเป็น Windows-874 แล้วภาษาไทยเพี้ยน
- กัน CSV/formula injection: ค่าที่ขึ้นต้นด้วย `= + - @` ใส่ `'` นำหน้า (ชื่อ `=HYPERLINK(...)` จะไม่ถูกรันใน Excel)
- ข้อจำกัด: Excel ตัด 0 หน้าเบอร์โทรตอนเปิด CSV (เป็นพฤติกรรมของ Excel) — ตอนนำเข้ากลับ (4.8) ระบบเติม 0 ให้

## 4.8 นำเข้า CSV (Admin)
- `/Contacts/Import` + ไฟล์ตัวอย่าง; คอลัมน์บังคับ `FirstName, LastName, Phone, Email, Password` (ใช้หัวภาษาไทยได้)
- ตรวจทุกแถวก่อน: กฎเดียวกับฟอร์ม (DataAnnotations), อีเมลซ้ำในไฟล์/ในระบบ, ทีม (`ทีม` / `แผนก / ทีม` / `ฝ่าย / แผนก / ทีม`),
  ตำแหน่ง, ความสัมพันธ์, หัวหน้า (คนในระบบหรือคนในไฟล์), หัวหน้าวนลูปกันเองในไฟล์
- ผิดแม้จุดเดียว → ไม่บันทึกเลย แสดงตาราง แถว / คอลัมน์ / ค่า / เหตุผล ทุกจุด
- ผ่านหมด → `BeginTransactionAsync` (ใน execution strategy) + `SaveChanges` ครั้งเดียว: ล้มกลางทาง = rollback ทั้งไฟล์
- query อ้างอิงครั้งเดียวต่อไฟล์ (อีเมลทั้งไฟล์ใน 1 query ด้วย OPENJSON) ไม่ query ทีละแถว
- รับเฉพาะ UTF-8 (บอกวิธี Save As จาก Excel ถ้าไม่ใช่), ≤ 2 MB, ≤ 1,000 แถว, hash รหัสผ่านแบบขนาน

## 4.9 Web API
- `GET /api/contacts?search=&teamId=&roleId=&sort=&desc=&page=&pageSize=` → `{ items, page, pageSize, totalCount, totalPages }`
- `GET /api/contacts/{id}` → `ContactDto` หรือ 404
- DTO แยกจาก entity (ไม่มี Password/RowVersion/สถานะล็อก); `pageSize` 1–100 ผิด → 400 ProblemDetails
- ยืนยันตัวตนด้วย cookie เดียวกับเว็บ; `/api/*` ยังไม่ login = 401, ไม่มีสิทธิ์ = 403 (ไม่ redirect เป็น HTML)
- เอกสาร: `GET /openapi/v1.json` (package `Microsoft.AspNetCore.OpenApi`) — เปิดใน Postman/Scalar/Swagger Editor ได้

## 4.10 Health check + CI
- `GET /health` (ไม่ต้อง login) → `{"status":"Healthy","checks":[{"name":"database",...}]}`
  - ต่อ DB ไม่ได้ → 503 Unhealthy, มี migration ค้าง → Degraded; ไม่ส่งรายละเอียด exception ออกไป
- docker-compose: service `web` มี healthcheck เรียก `/health` (ใช้ bash `/dev/tcp` เพราะ image ไม่มี curl) → `docker compose ps` แสดง healthy
- `.github/workflows/ci.yml`: ทุก PR และ push เข้า main → restore, build, test (รวม Testcontainers), อัปโหลดผล test, และตรวจว่า Docker image build ได้

---

## Migration ระดับ 4 และการย้อนกลับ
| migration | ทำอะไร | ย้อนกลับแล้วเสียอะไร |
|---|---|---|
| `AddContactIsAdmin` | คอลัมน์ IsAdmin + ตั้งคนแรกเป็น Admin | สิทธิ์ Admin ที่ตั้งไว้ |
| `AddAccountLockout` | AccessFailedCount, LockoutEnd | ตัวนับ/สถานะล็อก (ไม่มีผลกับข้อมูลพนักงาน) |

```bash
dotnet ef database update AddContactIsAdmin --project itoscon     # ย้อน 4.3
dotnet ef database update AddContactSearchIndexes --project itoscon # ย้อน 4.1 (กลับไปเท่าระดับ 3)
```

## ก่อนส่ง PR ต้องทำเอง
- `dotnet test` บนเครื่องที่เปิด Docker ให้ผ่านทั้งหมด (หรือดูผลใน GitHub Actions)
- เวอร์ชัน package ของ test (`xunit 2.9.3`, `xunit.runner.visualstudio 2.8.2`, `Microsoft.NET.Test.Sdk 17.14.1`,
  `Testcontainers.MsSql 4.4.0`, `Microsoft.AspNetCore.Mvc.Testing` / `Microsoft.AspNetCore.OpenApi 10.0.15`) — ถ้า NuGet แจ้งว่ามีใหม่กว่า อัปเดตได้
- แนบภาพหน้าจอ: หน้า 403, รายชื่อที่เงินเดือนเป็น •••• (login เป็นคนทั่วไป), ข้อความล็อกบัญชี, หน้านำเข้าที่มีตารางข้อผิดพลาด, `/health`, `/openapi/v1.json`
