using itoscon.Services;

namespace itoscon.Tests.Unit;

// (4.4) การเช็กหัวหน้าวนลูป (ฟังก์ชันล้วน ไม่ใช้ฐานข้อมูล)
// แผนผังในแต่ละ test เขียนเป็น "คน → หัวหน้า"
public class ManagerChainTests
{
    private static Func<int, int?> Chart(params (int Person, int? Manager)[] links)
    {
        var map = links.ToDictionary(l => l.Person, l => l.Manager);
        return id => map.GetValueOrDefault(id);
    }

    // 1 → ไม่มี, 2 → 1, 3 → 2, 4 → 3
    private static readonly Func<int, int?> Line = Chart((1, null), (2, 1), (3, 2), (4, 3));

    [Fact]
    public void NoManager_NeverCycles()
    {
        Assert.False(ManagerChain.CreatesCycle(2, null, Line));
    }

    [Fact]
    public void SelfAsManager_IsCycle()
    {
        Assert.True(ManagerChain.CreatesCycle(3, 3, Line));
    }

    [Fact]
    public void ManagerAboveInChain_IsFine()
    {
        // 4 ย้ายไปขึ้นกับ 1 โดยตรง
        Assert.False(ManagerChain.CreatesCycle(4, 1, Line));
    }

    [Fact]
    public void DirectSubordinateAsManager_IsCycle()
    {
        // 2 → 3 แต่ 3 → 2 อยู่แล้ว
        Assert.True(ManagerChain.CreatesCycle(2, 3, Line));
    }

    [Fact]
    public void DeepSubordinateAsManager_IsCycle()
    {
        // 1 → 4 แต่ 4 → 3 → 2 → 1
        Assert.True(ManagerChain.CreatesCycle(1, 4, Line));
    }

    [Fact]
    public void ManagerInAnotherBranch_IsFine()
    {
        // 5 → 1 (อีกสาย), ให้ 4 ขึ้นกับ 5
        var chart = Chart((1, null), (2, 1), (3, 2), (4, 3), (5, 1));
        Assert.False(ManagerChain.CreatesCycle(4, 5, chart));
    }

    [Fact]
    public void UnknownManager_StopsWithoutCycle()
    {
        // หัวหน้าที่ไม่อยู่ในแผนผัง (managerOf คืน null) = จบสาย
        Assert.False(ManagerChain.CreatesCycle(4, 99, Line));
    }

    [Fact]
    public void ExistingLoopElsewhere_IsRejected_InsteadOfLoopingForever()
    {
        // ข้อมูลเดิมเสีย: 7 → 8 → 7 (ไม่ผ่านคนที่กำลังแก้) ต้องจบและไม่ให้บันทึก
        var broken = Chart((7, 8), (8, 7));
        Assert.True(ManagerChain.CreatesCycle(1, 7, broken));
    }

    [Fact]
    public void VeryDeepChain_IsRejected()
    {
        // สายยาวเกิน MaxDepth ถือว่าผิดปกติ
        Func<int, int?> endless = id => id + 1;
        Assert.True(ManagerChain.CreatesCycle(0, 1, endless));
    }
}
