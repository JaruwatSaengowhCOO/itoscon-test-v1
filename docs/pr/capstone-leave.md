# Capstone — ระบบการลา

branch `feature/capstone-leave` ต่อจาก `feature/level4` (PR base = `feature/level4` หรือ branch ระดับ 4 ที่ merge แล้ว)
migration: `20261203083000_AddLeaveSystem`

## ใช้งาน
เมนู **การลา** (ทุกคนที่ login)

| หน้า | URL | ใครใช้ |
|---|---|---|
| ใบลาของฉัน + สิทธิ์คงเหลือ | `/Leave?year=2026` | ทุกคน |
| ยื่นใบลา | `/Leave/Create` | ทุกคน |
| อนุมัติใบลา | `/Leave/Approvals` | หัวหน้าตรง (ManagerId) และ Admin (ใบลาของคนที่ไม่มีหัวหน้า) — คนอื่นเปิดได้แต่ไม่เห็นใบลาของใคร |
| รายงานการลา | `/Leave/Report?year=2026` | ทุกคน — ส่วน "ใครลาวันนี้" เห็นตามสิทธิ์ (ดูข้อ 5) |

## ไฟล์
| ไฟล์ | หน้าที่ |
|---|---|
| `Models/Leave.cs` | `LeaveType`, `LeaveRequest`, `LeaveStatus` |
| `Data/AppDbContext.cs` | FK, index, ข้อมูลตั้งต้น 3 ประเภท (`HasData`), query filter |
| `Migrations/20261203083000_AddLeaveSystem.cs` | สร้าง 2 ตาราง + index + ข้อมูลตั้งต้น / Down ลบทิ้ง |
| `Services/LeaveService.cs` | กฎทั้งหมด: นับวันทำงาน, วันทับ, สิทธิ์คงเหลือ, อนุมัติ, รายงาน |
| `Controllers/LeaveController.cs` | งาน HTTP อย่างเดียว (รับฟอร์ม, ModelState, TempData, เลือก View) |
| `Models/LeaveViewModels.cs` | ฟอร์มยื่นใบลา + model ของแต่ละหน้า |
| `Views/Leave/*` | 4 หน้า + partial (แถบเมนู, การ์ดสิทธิ์, สถานะ, ข้อความแจ้ง) |
| `itoscon.Tests/Unit/LeaveDaysTests.cs` | นับวันทำงาน, อ่านวันที่ (ไม่ใช้ DB) |
| `itoscon.Tests/Services/LeaveServiceTests.cs` | กฎทั้งหมดกับ SQL Server จริง (Testcontainers) |
| `itoscon.Tests/Integration/LeaveWebTests.cs` | ผ่าน HTTP ทั้งระบบ (cookie, antiforgery, สิทธิ์) |

## ตามข้อโจทย์

### 1. ตาราง + migration
- `LeaveTypes(Id, Code, DaysPerYear)` — `Code` unique; ข้อมูลตั้งต้น ลาป่วย 30 / ลากิจ 6 / พักร้อน 10 วันทำงานต่อปี ใส่ด้วย `HasData` จึงอยู่ใน migration (ย้อนกลับได้)
  เก็บเป็นรหัส (`Sick`) แล้วแปลไทย/อังกฤษตอนแสดงด้วย `leave.type.<Code>` ใน th.json / en.json
- `LeaveRequests(ContactId=ผู้ขอ, LeaveTypeId, StartDate, EndDate, WorkingDays, Reason, Status, ApproverId, DecidedAt, RowVersion, CreatedAt, UpdatedAt)`
  - วันที่เป็นชนิด `date` (`DateOnly`) — ลาเต็มวันเท่านั้น
  - `WorkingDays` คำนวณครั้งเดียวตอนยื่น เก็บไว้ในแถว → รายงานใช้ `SUM` บน SQL ได้ทันที
- การลบ (FK):
  - ผู้ขอ → `Restrict`: พนักงานถูกลบแบบ soft delete อยู่แล้ว ใบลาเป็นหลักฐานย้อนหลังจึงห้ามหายตาม
  - ผู้อนุมัติ → `NoAction`: SQL Server ไม่ยอมให้มี cascade หลายเส้นทางไปตาราง Contacts
  - ประเภท → `Restrict`: ลบประเภทที่มีใบลาใช้อยู่ไม่ได้
- `HasQueryFilter(r => !r.Requester.IsDeleted)` ซ่อนใบลาของคนที่ถูกลบ ให้ตรงกับ filter ของ Contact (3.3)

### 2. ยื่นใบลา: กันวันทับ + กันเกินสิทธิ์ (นับเฉพาะวันทำงาน)
`LeaveService.SubmitAsync`
1. ตรวจช่วงวันที่: ปีนอก 2000–2100 / สิ้นสุดก่อนเริ่ม / **ย้อนหลังเกิน 30 วัน** / ข้ามปี / ไม่มีวันทำงานเลย → ปฏิเสธ
   - ย้อนหลัง: วันเริ่มต้องไม่ก่อน `วันนี้ (เวลาไทย) − 30 วัน` (`LeaveService.MaxBackdateDays`) ช่องวันที่ในฟอร์มมี `min` ช่วยด้วย แต่ server ตรวจซ้ำเสมอ
   - **ข้ามปีไม่ได้** เพราะสิทธิ์นับรายปี (ปีของวันเริ่ม) — ให้แยกเป็น 2 ใบ
2. `CountWorkingDays` นับจันทร์–ศุกร์ (รวมวันแรกและวันสุดท้าย)
3. ใน **transaction ระดับ Serializable**:
   - วันทับ: `ContactId = ฉัน AND Status IN (รอ, อนุมัติ) AND StartDate <= วันสิ้นสุดใหม่ AND EndDate >= วันเริ่มใหม่` → `EXISTS`
     ห้ามทับทุกประเภท (ลาป่วยกับพักร้อนวันเดียวกันก็ไม่ได้)
   - สิทธิ์: `SUM(WorkingDays)` ของประเภทนั้นในปีนั้น (รอ + อนุมัติ) + วันใหม่ ต้องไม่เกิน `DaysPerYear`
     ใบที่ **รออนุมัติ** นับด้วย ไม่งั้นยื่นหลายใบพร้อมกันจนเกินสิทธิ์ได้; ใบที่ถูกปฏิเสธ/ยกเลิกไม่นับ
   - INSERT แล้ว commit

**ทำไม Serializable:** ถ้าผู้ใช้กดส่ง 2 แท็บพร้อมกัน ทั้งสอง request อาจเช็กผ่านก่อนที่อีกฝั่งจะ INSERT
Serializable ทำให้ SQL Server ล็อกช่วงของ index `(ContactId, Status, StartDate)` ที่อ่านไป request ที่สองต้องรอ
หรือถูกเลือกเป็น deadlock victim (1205) แล้ว `EnableRetryOnFailure` ลองใหม่ รอบใหม่เห็นใบแรกแล้วตอบ "วันทับ"
(test: `Submit_SameRequestTwiceInParallel_OnlyOneIsSaved`)

**วันที่จากฟอร์ม:** `<input type="date">` ส่งมาเป็น `yyyy-MM-dd` เสมอ แต่ culture ของระบบเป็น th-TH ซึ่งใช้ปฏิทินพุทธศักราช
ถ้าปล่อยให้ model binding แปลงเอง `2027-01-04` จะกลายเป็นปี ค.ศ. 1484 → view model รับเป็น string แล้ว `LeaveService.ParseDate` แปลงด้วย `InvariantCulture`

### 3. หัวหน้าตรงเห็นและอนุมัติได้เฉพาะลูกน้องตัวเอง (ตรวจฝั่ง server)
**ใครอนุมัติได้** (กฎเดียวกันทั้งกล่องอนุมัติ ตัวนับ และตอนกดปุ่ม)
1. หัวหน้าตรงของผู้ขอ (`Requester.ManagerId = ฉัน`)
2. ถ้าผู้ขอ **ไม่มีหัวหน้า** (เช่น CEO หรือหัวหน้าถูกลบ) → **Admin** คนไหนก็ได้ ยกเว้นตัวผู้ขอเอง
   - Admin ข้ามหัวหน้าไปอนุมัติใบลาของคนที่มีหัวหน้าอยู่แล้วไม่ได้
   - สิทธิ์ Admin อ่านจาก DB ตอนกด ไม่ใช่จาก cookie (ถ้าถูกถอด Admin ระหว่าง login อยู่ จะอนุมัติไม่ได้ทันที)
   - ในกล่องอนุมัติมีป้าย "ไม่มีหัวหน้า" ให้รู้ว่าใบนี้มาถึง Admin เพราะอะไร

- กล่องอนุมัติ: `WHERE Status = รอ AND (Requester.ManagerId = ฉัน OR (@isAdmin = 1 AND Requester.ManagerId IS NULL AND ContactId <> ฉัน))` (JOIN ใน SQL)
- `ApproveAsync` / `RejectAsync` อ่าน `ManagerId` ของผู้ขอ **จาก DB ตอนกด** แล้วเทียบกับผู้ใช้จาก cookie
  ไม่เชื่อค่าใด ๆ จากฟอร์ม → คนอื่น (รวมถึงผู้ขอเอง) ยิง POST ตรงได้ผล 403 (`Forbid()` → หน้า AccessDenied) และใบลาไม่เปลี่ยน
- id ของ "ตัวเอง" มาจาก claim เสมอ: ยื่นในนามคนอื่น/ตั้ง Status เองไม่ได้ เพราะ `LeaveFormViewModel` ไม่มีช่องเหล่านั้น (over-posting)

### 4. กันกดซ้ำพร้อมกัน + transaction
- `LeaveRequest.RowVersion` (`[Timestamp]`) — หน้ากล่องอนุมัติฝังค่า RowVersion ไว้ในฟอร์ม
- ตอนกด: `Entry(request).Property(r => r.RowVersion).OriginalValue = ค่าจากฟอร์ม` แล้ว UPDATE
  EF ใส่ `WHERE Id = @id AND RowVersion = @ค่าเดิม` ถ้ามีคนแก้ไปก่อน (อีกแท็บกด / ผู้ขอยกเลิก) ได้ 0 แถว → `DbUpdateConcurrencyException` → แจ้ง "ใบลานี้เพิ่งถูกเปลี่ยน"
- ตรวจสิทธิ์หัวหน้า → ตรวจสถานะยังรอ → UPDATE อยู่ใน transaction เดียวกัน (ใน execution strategy เพราะเปิด `EnableRetryOnFailure`)
- ผู้ขอยกเลิกใบที่ยังรอได้ (ใช้ RowVersion แบบเดียวกัน กันชนกับหัวหน้าที่กำลังกดอนุมัติ)

### 5. รายงาน (GroupBy บน SQL Server ทั้งหมด)
| รายงาน | SQL หลัก |
|---|---|
| วันลาคงเหลือของฉัน | `GROUP BY LeaveTypeId` + `SUM(CASE WHEN Status = 1 ...)` แยกอนุมัติ/รอ ใน query เดียว |
| วันลาต่อแผนกต่อเดือน | `GROUP BY Department.Name, DATEPART(month, StartDate)` + `COUNT(*)`, `SUM(WorkingDays)` (เฉพาะที่อนุมัติ) |
| ใครลาวันนี้ | รายชื่อ: `WHERE Status = 1 AND StartDate <= @today AND EndDate >= @today` + เงื่อนไขสิทธิ์; จำนวนต่อแผนก: `GROUP BY Department.Name` + `COUNT(DISTINCT ContactId)` (นับเฉพาะคนที่เห็นได้) |

**สิทธิ์ดู "ใครลาวันนี้"** (`GetViewScopeAsync` อ่านจาก DB ไม่ใช่ cookie, กรองใน SQL)
| ผู้ดู | เห็น |
|---|---|
| Admin | ทุกคน |
| หัวหน้า (มีลูกน้องตรง) | ตัวเอง + ลูกน้องตรง |
| พนักงานทั่วไป | เฉพาะของตัวเอง |

รายงานวันลาต่อแผนกต่อเดือนเป็นตัวเลขรวม ไม่มีชื่อคน จึงยังเปิดให้ทุกคนเห็น

- วันที่ทุกจุดในหน้าการลาแสดงเป็น **ค.ศ.** (`LeaveService.FormatDate` ใช้ InvariantCulture) ตรงกับช่องเลือกปี
- "วันนี้" ใช้เวลาไทย (`TimeProvider` → Asia/Bangkok) เพราะ server ใน Docker เป็น UTC
- ตาราง แผนก × 12 เดือน จัดรูปใน View จากผลรวมที่ SQL คำนวณมาแล้ว (ไม่ได้ดึงใบลามารวมใน C#)

### 6. Test
| กรณีที่โจทย์บังคับ | Service (SQL จริง) | HTTP |
|---|---|---|
| ลาเกินสิทธิ์ | `Submit_OverBalance_IsRejected`, `Submit_MoreThanEntitlementInOneRequest_IsRejected` | `Submit_OverBalance_ShowsFormAndSavesNothing` |
| วันทับกัน | `Submit_OverlappingDates_IsRejected` (5 แบบ), `Submit_SameRequestTwiceInParallel_OnlyOneIsSaved` | `Submit_OverlappingDates_ShowsFormAndKeepsOneRequest` |
| คนที่ไม่ใช่หัวหน้าอนุมัติ | `Approve_ByNonManager_IsRejectedAndUnchanged` (คนนอก, ตัวเอง, เพื่อนร่วมทีม) | `Approve_ByNonManager_IsForbiddenAndUnchanged` |
| ผู้ขอไม่มีหัวหน้า → Admin | `Approve_RequesterWithoutManager_ByAdmin_Succeeds`, `..._ByNonAdmin_IsRejected`, `Approve_RequesterWithManager_ByAdmin_IsRejected`, `Approve_AdminOwnRequest_IsRejected`, `Inbox_Admin_SeesRequestsOfPeopleWithoutManager_ExceptOwn`, `ManagerDeleted_PendingRequestMovesToAdmin` | `Approve_RequesterWithoutManager_ByAdmin_ApprovesViaHttp` |

เพิ่มเติม: ขอบเขตสิทธิ์พอดี, ใบที่ถูกปฏิเสธคืนสิทธิ์, วันติดกันไม่นับทับ, ช่วงวันที่ผิด, ประเภทไม่มีจริง, RowVersion เก่า, กดอนุมัติ/ปฏิเสธพร้อมกัน, ยกเลิกเฉพาะของตัวเอง, รายงาน, เวลาไทย, antiforgery, over-posting, หน้าเว็บทุกหน้า

```bash
dotnet test                                            # ต้องมี Docker (Testcontainers เปิด SQL Server ให้เอง)
dotnet test --filter "FullyQualifiedName~Leave"        # เฉพาะระบบการลา
```

## ประสิทธิภาพ (ดู SQL ใน log)
- ทุกหน้าเป็น query เดียวต่อรายการ (projection ด้วย `Select` → JOIN ผู้ขอ/ทีม/แผนก/ประเภท/ผู้อนุมัติ ใน SQL เดียว) ไม่มี N+1
- index:
  - `IX_LeaveRequests_ContactId_Status_StartDate INCLUDE (EndDate, LeaveTypeId, WorkingDays)` — วันทับ/สิทธิ์/ใบลาของฉัน (seek แล้วไม่ต้องกลับไปอ่านตาราง)
  - `IX_LeaveRequests_Status_StartDate_EndDate INCLUDE (ContactId, WorkingDays)` — ใครลาวันนี้ / รายงานรายเดือน
  - กล่องอนุมัติใช้ index `IX_Contacts_ManagerId` ที่มีอยู่แล้ว
  - `IX_LeaveTypes_Code` unique

## ย้อนกลับ / ข้อมูลเดิม
```bash
dotnet ef database update AddAccountLockout --project itoscon   # ลบตาราง LeaveRequests, LeaveTypes (ใบลาทั้งหมดหาย)
dotnet ef database update --project itoscon                     # ขึ้นใหม่ (ได้ 3 ประเภทตั้งต้นกลับมา)
```
ตารางเดิมไม่ถูกแก้ จึงย้อนได้โดยไม่กระทบข้อมูลพนักงาน

## ผลการรีวิว (แก้แล้ว)
- ยื่นใบลาวันที่ `9999-12-31` (แก้ฟอร์มเอง) ทำให้ `AddDays` ล้นแล้วได้ error 500 → จำกัดปี 2000–2100 ตอบ "ช่วงวันที่ไม่ถูกต้อง"
- พนักงานถูกลบแต่ใบลาที่ยังรออนุมัติค้างอยู่ → ยกเลิกใบที่รออยู่ใน SaveChanges เดียวกับการลบ (ใบที่อนุมัติแล้วเก็บไว้)
- รายการประเภท/สิทธิ์ในฟอร์มเป็นข้อมูลแสดงผล → `[BindNever]` ไม่ให้รับค่าจากฟอร์ม
- ลาย้อนหลังได้ไม่จำกัด → ไม่เกิน 30 วัน
- "ใครลาวันนี้" ทุกคนเห็นทุกคน (รวมลาป่วย) → จำกัดตามสิทธิ์ Admin / หัวหน้า / ตัวเอง
- วันที่ในตารางเป็น พ.ศ. แต่ช่องปีเป็น ค.ศ. → แสดง ค.ศ. ทั้งหมด
- web test ใช้วันที่ตายตัว (ม.ค. 2027) จะ fail เมื่อเวลาผ่านไปเพราะกฎย้อนหลัง → ใช้วันจันทร์แรกของปีหน้าเสมอ

## ข้อจำกัด / ทำต่อได้
- ยังไม่มีตารางวันหยุดนักขัตฤกษ์ (นับแค่เสาร์–อาทิตย์) — ถ้าเพิ่ม ให้แก้ที่ `CountWorkingDays` ที่เดียว
- ใบลาที่คร่อมสองเดือนนับเข้าเดือนของวันเริ่มในรายงานรายเดือน (แยกตามวันจริงต้องมีตารางปฏิทิน)
- ลาครึ่งวันยังไม่รองรับ
- ช่องเลือกวันที่ (`<input type="date">`) แสดงรูปแบบตามการตั้งค่าของเบราว์เซอร์/Windows ระบบควบคุมไม่ได้ (ค่าที่ส่งมาเป็น ค.ศ. เสมอ)
- ถ้าหัวหน้าถูกลบ ลูกน้องจะไม่มีหัวหน้า (ManagerId = null) ใบลาที่รออยู่จะย้ายไปที่กล่องอนุมัติของ Admin อัตโนมัติ
- ถ้าระบบมี Admin คนเดียวและ Admin คนนั้นไม่มีหัวหน้า ใบลาของ Admin เองจะไม่มีใครอนุมัติ (ระบบกันไม่ให้เหลือ Admin น้อยกว่า 1 คนอยู่แล้ว ให้ตั้ง Admin เพิ่มอีกคน หรือตั้งหัวหน้าให้ Admin)
- `--remove-demo` ลบใบลาของพนักงาน demo ก่อนลบตัวพนักงาน (FK ไม่ cascade)
- ถ้าใช้สคริปต์ข้อมูลตัวอย่าง (sample data SQL) ที่ลบพนักงานทิ้งก่อนสร้างใหม่ ต้องลบใบลาก่อน: `DELETE FROM LeaveRequests;`
