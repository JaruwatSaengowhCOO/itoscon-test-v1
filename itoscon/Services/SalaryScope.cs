namespace itoscon.Services;

// (4.2) ขอบเขตเงินเดือนที่ผู้ใช้คนหนึ่งเห็นได้
//   Admin      → ทุกคน (All = true)
//   คนทั่วไป   → ตัวเอง + ลูกน้องทั้งสาย (ลูกน้องตรง และลูกน้องของลูกน้องลงไป)
// ใช้ "ใน query" (Select/OrderBy/Where) ไม่ใช่แค่ซ่อนใน View: เงินเดือนที่ไม่มีสิทธิ์จะไม่ออกจาก SQL Server เลย
public sealed record SalaryScope(bool All, IReadOnlyList<int> VisibleIds)
{
    public static readonly SalaryScope Everyone = new(true, []);
    public static readonly SalaryScope Nobody = new(false, []);

    public bool CanSee(int contactId) => All || VisibleIds.Contains(contactId);
}
