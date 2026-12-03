using System.Text;
using itoscon.Services;

namespace itoscon.Tests.Unit;

// (4.7/4.8) อ่าน/เขียน CSV
public class CsvTests
{
    [Fact]
    public void Build_StartsWithUtf8Bom_AndUsesCrLf()
    {
        var bytes = Csv.Build([["ชื่อ", "นามสกุล"], ["สมชาย", "ใจดี"]]);

        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3).ToArray());
        Assert.Equal("ชื่อ,นามสกุล\r\nสมชาย,ใจดี\r\n", Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3));
    }

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("a,b", "\"a,b\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [InlineData("line1\nline2", "\"line1\nline2\"")]
    [InlineData(" padded ", "\" padded \"")]
    [InlineData(null, "")]
    public void Escape_QuotesWhenNeeded(string? value, string expected)
    {
        Assert.Equal(expected, Csv.Escape(value));
    }

    [Theory]
    [InlineData("=1+1", "'=1+1")]
    [InlineData("+66812345678", "'+66812345678")]
    [InlineData("@SUM(A1)", "'@SUM(A1)")]
    [InlineData("-cmd", "'-cmd")]
    [InlineData("-1500", "-1500")] // ตัวเลขติดลบปกติไม่ต้องใส่ '
    public void Escape_BlocksSpreadsheetFormulas(string value, string expected)
    {
        Assert.Equal(expected, Csv.Escape(value));
    }

    [Fact]
    public void Parse_HandlesQuotesCommasNewlinesAndEmptyLines()
    {
        var rows = Csv.Parse("a,\"b,c\",\"d \"\"q\"\"\"\r\n\"multi\nline\",,x\n\n");

        Assert.Equal(2, rows.Count);
        Assert.Equal(new[] { "a", "b,c", "d \"q\"" }, rows[0]);
        Assert.Equal(new[] { "multi\nline", "", "x" }, rows[1]);
    }

    [Fact]
    public void BuildThenParse_RoundTrips()
    {
        string[][] data = [["ชื่อ", "หมายเหตุ"], ["สมชาย", "มี , และ \" และ\nขึ้นบรรทัด"]];
        var text = Csv.DecodeUtf8(Csv.Build(data))!;

        var parsed = Csv.Parse(text);
        Assert.Equal(data[0], parsed[0]);
        Assert.Equal(data[1], parsed[1]);
    }

    [Fact]
    public void DecodeUtf8_RemovesBom()
    {
        var text = Csv.DecodeUtf8([0xEF, 0xBB, 0xBF, (byte)'a']);
        Assert.Equal("a", text);
    }

    [Fact]
    public void DecodeUtf8_RejectsWindows874Bytes()
    {
        // "ก" ใน Windows-874 = 0xA1 ซึ่งไม่ใช่ UTF-8 ที่ถูกต้อง (Excel บันทึกเป็น CSV ธรรมดา)
        Assert.Null(Csv.DecodeUtf8([0xA1, (byte)',', (byte)'a']));
    }

    [Theory]
    [InlineData("812345678", "0812345678")]  // Excel ตัด 0 หน้า
    [InlineData("21234567", "021234567")]
    [InlineData("081-234-5678", "0812345678")]
    [InlineData("081 234 5678", "0812345678")]
    [InlineData("0812345678", "0812345678")]
    [InlineData("abc", "abc")]               // ไม่ใช่ตัวเลข: ปล่อยให้ validation ฟ้อง
    public void NormalizePhone(string input, string expected)
    {
        Assert.Equal(expected, ContactImportService.NormalizePhone(input));
    }
}
