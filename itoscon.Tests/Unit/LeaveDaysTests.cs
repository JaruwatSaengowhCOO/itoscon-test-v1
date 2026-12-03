using itoscon.Services;

namespace itoscon.Tests.Unit;

// (C.2) นับวันทำงานและอ่านวันที่ — ไม่ต้องใช้ฐานข้อมูล
public class LeaveDaysTests
{
    private static DateOnly D(string s) => DateOnly.Parse(s, System.Globalization.CultureInfo.InvariantCulture);

    [Theory]
    [InlineData("2027-01-04", "2027-01-04", 1)]  // จันทร์วันเดียว
    [InlineData("2027-01-04", "2027-01-08", 5)]  // จันทร์–ศุกร์
    [InlineData("2027-01-04", "2027-01-10", 5)]  // จันทร์–อาทิตย์ (ไม่นับเสาร์–อาทิตย์)
    [InlineData("2027-01-08", "2027-01-11", 2)]  // ศุกร์–จันทร์ คร่อมสุดสัปดาห์
    [InlineData("2027-01-09", "2027-01-10", 0)]  // เสาร์–อาทิตย์อย่างเดียว
    [InlineData("2027-01-04", "2027-01-17", 10)] // 2 สัปดาห์
    public void CountWorkingDays_SkipsWeekends(string start, string end, int expected) =>
        Assert.Equal(expected, LeaveService.CountWorkingDays(D(start), D(end)));

    [Fact]
    public void CountWorkingDays_EndBeforeStart_IsZero() =>
        Assert.Equal(0, LeaveService.CountWorkingDays(D("2027-01-08"), D("2027-01-04")));

    [Fact]
    public void ParseDate_ReadsIsoDate_RegardlessOfThaiCulture()
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            // th-TH ใช้ปฏิทินพุทธศักราช: ถ้าอ่านตาม culture ปี 2027 จะเพี้ยน
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("th-TH");
            Assert.Equal(new DateOnly(2027, 1, 4), LeaveService.ParseDate("2027-01-04"));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void FormatDate_IsGregorian_EvenInThaiCulture()
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("th-TH");
            Assert.Equal("04/01/2027", LeaveService.FormatDate(new DateOnly(2027, 1, 4))); // ไม่ใช่ 04/01/2570
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData((string?)null)]
    [InlineData("")]
    [InlineData("04/01/2027")]
    [InlineData("2027-02-30")]
    public void ParseDate_InvalidInput_ReturnsNull(string? value) =>
        Assert.Null(LeaveService.ParseDate(value));
}
