# ระดับ 3 — ลำดับ branch / PR

แต่ละข้อแยก branch ตามกติกา แต่ต่อกันเป็นชั้น (stacked) เพราะทุกข้อแก้ `Contact` / `AppDbContext` และ migration snapshot ร่วมกัน
ถ้าแยกจาก main ทุก branch, snapshot จะ conflict กันทุก PR

| ลำดับ | branch | PR base | migration | เอกสาร |
|---|---|---|---|---|
| 0 | `feature/level2-reports` | `main` (หรือ `feature/level1-contact-list`) | - | งานระดับ 2 ที่ยังไม่เคย commit + แก้ subnet Docker |
| 0.5 | `feature/2.6-org-usage-counts` | `feature/level2-reports` | - | 2.6 ที่ยังขาด: หน้าองค์กรแสดงจำนวนคนข้าง Role/SubRole + ซ่อนปุ่มลบ |
| 1 | `feature/3.1-unique-email` | `feature/2.6-org-usage-counts` | `AddUniqueEmailIndex` | [3.1](3.1-unique-email.md) |
| 2 | `feature/3.2-audit-timestamps` | `feature/3.1-unique-email` | `AddAuditTimestamps` | [3.2](3.2-audit-timestamps.md) |
| 3 | `feature/3.3-soft-delete` | `feature/3.2-audit-timestamps` | `AddSoftDelete` | [3.3](3.3-soft-delete.md) |
| 4 | `feature/3.4-concurrency` | `feature/3.3-soft-delete` | `AddContactRowVersion` | [3.4](3.4-concurrency.md) |
| 5 | `feature/3.6-salary-history` | `feature/3.4-concurrency` | `AddSalaryHistory` | [3.6](3.6-salary-history.md) |
| 6 | `feature/3.5-bulk-update` | `feature/3.6-salary-history` | - | [3.5](3.5-bulk-update.md) |
| 7 | `feature/3.7-no-tracking-perf` | `feature/3.5-bulk-update` | `AddContactSearchIndexes` | [3.7](3.7-no-tracking-perf.md) |

3.6 มาก่อน 3.5 เพราะการปรับเงินเดือนทั้งแผนก (3.5) ต้องบันทึกลงตารางประวัติของ 3.6

## ระดับ 4
branch `feature/level4` ต่อจาก `feature/3.7-no-tracking-perf` (PR base = `feature/3.7-no-tracking-perf` หรือ branch ระดับ 3 ที่ merge แล้ว)
1 commit ต่อ 1 ข้อ — รายละเอียดทั้งหมดอยู่ใน [level4.md](level4.md)

| migration | ข้อ |
|---|---|
| `AddContactIsAdmin` | 4.1 |
| `AddAccountLockout` | 4.3 |

## Capstone — ระบบการลา
branch `feature/capstone-leave` ต่อจาก `feature/level4` — รายละเอียดอยู่ใน [capstone-leave.md](capstone-leave.md)

| migration | ข้อ |
|---|---|
| `AddLeaveSystem` | C.1 (ตาราง LeaveTypes + LeaveRequests พร้อมข้อมูลตั้งต้น) |

## ตรวจย้อนกลับ migration (กติกาเสริม)
```bash
dotnet ef database update                                   # ขึ้นถึงตัวล่าสุด
dotnet ef database update AddAccountLockout --project itoscon      # ย้อน capstone (ใบลาหาย)
dotnet ef database update AddSalaryHistory --project itoscon       # ย้อน 3.7
dotnet ef database update AddContactRowVersion --project itoscon   # ย้อน 3.6 (ประวัติเงินเดือนหาย)
dotnet ef database update AddSoftDelete --project itoscon          # ย้อน 3.4
dotnet ef database update AddAuditTimestamps --project itoscon     # ย้อน 3.3 (คนที่ถูกลบกลับมาแสดง)
dotnet ef database update AddUniqueEmailIndex --project itoscon    # ย้อน 3.2
dotnet ef database update InitialCreate --project itoscon          # ย้อน 3.1
dotnet ef database update --project itoscon                        # ขึ้นใหม่ทั้งหมด
```
ข้อมูลที่หายตอนย้อนแต่ละตัว เขียนไว้ในหัวข้อ "ย้อนกลับ / ข้อมูลเดิม" ของแต่ละไฟล์

## ยังต้องทำเองก่อนส่ง PR
- รันจริงกับ SQL Server แล้วแนบภาพหน้าจอ + SQL จาก log (เปิด `Microsoft.EntityFrameworkCore.Database.Command` เป็น `Information`)
- กรอกตารางเวลาก่อน/หลังใน 3.7 จาก `--benchmark`
