namespace itoscon.Services;

// (4.4/4.6) ตรรกะเช็กสายหัวหน้าวนลูป แยกเป็นฟังก์ชันล้วน (ไม่แตะฐานข้อมูล) เพื่อเขียน unit test ได้
// ใช้ทั้งตอนแก้ไขพนักงาน (ContactService) และตอนนำเข้า CSV (ContactImportService)
public static class ManagerChain
{
    // สายบังคับบัญชาที่ลึกเกินนี้ถือว่าผิดปกติ (ป้องกันวนไม่รู้จบถ้าข้อมูลเดิมเสีย)
    public const int MaxDepth = 1000;

    /// <summary>
    /// ถ้าตั้ง <paramref name="newManagerId"/> เป็นหัวหน้าของ <paramref name="contactId"/> แล้วจะเกิดวงวนหรือไม่
    /// เดินขึ้นจากหัวหน้าคนใหม่ไปเรื่อย ๆ ถ้าเจอตัวเอง = วงวน
    /// </summary>
    /// <param name="managerOf">คืนหัวหน้าของคนที่ระบุ (null = ไม่มีหัวหน้า / ไม่รู้จักคนนี้)</param>
    public static bool CreatesCycle(int contactId, int? newManagerId, Func<int, int?> managerOf)
    {
        if (newManagerId is not int start) return false;   // ไม่มีหัวหน้า ไม่มีทางวน
        if (start == contactId) return true;                 // ตั้งตัวเองเป็นหัวหน้า

        var visited = new HashSet<int>();
        int? cursor = start;
        for (var depth = 0; cursor is int current; depth++)
        {
            if (current == contactId) return true;
            // ข้อมูลเดิมวนกันเองอยู่แล้ว (ไม่ผ่านคนนี้) หรือลึกผิดปกติ: ถือว่าไม่ปลอดภัย ไม่ให้บันทึก
            if (!visited.Add(current) || depth >= MaxDepth) return true;
            cursor = managerOf(current);
        }
        return false; // เดินจนถึงคนที่ไม่มีหัวหน้าแล้วไม่เจอตัวเอง
    }
}
