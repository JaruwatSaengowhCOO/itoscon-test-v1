using System.Text;

namespace itoscon.Services;

// (4.7/4.8) อ่าน/เขียน CSV ตาม RFC 4180 (คั่นด้วย , ครอบด้วย " และ "" แทน " ในค่า)
public static class Csv
{
    // UTF-8 พร้อม BOM (EF BB BF) — Excel ใช้ BOM ตัดสินว่าไฟล์เป็น UTF-8
    // ถ้าไม่มี Excel จะเปิดด้วย code page ของเครื่อง (Windows-874) แล้วภาษาไทยเพี้ยน
    public static readonly UTF8Encoding Utf8WithBom = new(encoderShouldEmitUTF8Identifier: true);

    // ตัวอักษรนำหน้าที่ Excel ตีความเป็นสูตร: =1+1, +cmd, -2+3, @SUM(...)
    // ชื่อที่ขึ้นต้นด้วยตัวเหล่านี้ถ้าเปิดใน Excel จะถูกรันเป็นสูตร (CSV/formula injection)
    private static readonly char[] FormulaPrefixes = ['=', '+', '-', '@', '\t', '\r'];

    public static string Escape(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;

        // ใส่ ' นำหน้าเพื่อให้ Excel แสดงเป็นข้อความ (ยกเว้นตัวเลขติดลบล้วน เช่น -1500)
        // +66812345678 ก็ใส่ด้วย: ไม่งั้น Excel แปลงเป็นตัวเลขแล้วเครื่องหมาย + หาย
        var isNegativeNumber = value[0] == '-' &&
                               decimal.TryParse(value, System.Globalization.NumberStyles.Number,
                                   System.Globalization.CultureInfo.InvariantCulture, out _);
        if (Array.IndexOf(FormulaPrefixes, value[0]) >= 0 && !isNegativeNumber)
            value = "'" + value;

        var needsQuotes = value.IndexOfAny([',', '"', '\r', '\n']) >= 0 || value != value.Trim();
        return needsQuotes ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
    }

    // สร้างไฟล์ทั้งไฟล์: BOM + แถวคั่นด้วย CRLF
    public static byte[] Build(IEnumerable<IReadOnlyList<string?>> rows)
    {
        var sb = new StringBuilder();
        foreach (var row in rows)
            sb.Append(string.Join(',', row.Select(Escape))).Append("\r\n");

        var body = Utf8WithBom.GetBytes(sb.ToString());
        return [.. Utf8WithBom.GetPreamble(), .. body];
    }

    // ถอดรหัสแบบเข้มงวด: ไฟล์ที่ไม่ใช่ UTF-8 (เช่น Excel บันทึกเป็น CSV ธรรมดา = Windows-874) คืน null
    public static string? DecodeUtf8(byte[] bytes)
    {
        try
        {
            var text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
            return text.Length > 0 && text[0] == '﻿' ? text[1..] : text; // ตัด BOM
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    // แยกเป็นแถว/คอลัมน์ รองรับค่าที่มี , " และขึ้นบรรทัดใหม่อยู่ใน "..."
    // ข้ามบรรทัดว่างทั้งบรรทัด (เช่นบรรทัดสุดท้ายของไฟล์)
    public static List<List<string>> Parse(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;
        var fieldStarted = false;

        void EndField()
        {
            row.Add(field.ToString());
            field.Clear();
            fieldStarted = false;
        }

        void EndRow()
        {
            EndField();
            if (!(row.Count == 1 && row[0].Length == 0)) rows.Add(row);
            row = new List<string>();
        }

        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                    else inQuotes = false;
                }
                else field.Append(ch);
                continue;
            }

            switch (ch)
            {
                case '"' when !fieldStarted && field.Length == 0:
                    inQuotes = true;
                    fieldStarted = true;
                    break;
                case ',':
                    EndField();
                    break;
                case '\r':
                    if (i + 1 < text.Length && text[i + 1] == '\n') i++;
                    EndRow();
                    break;
                case '\n':
                    EndRow();
                    break;
                default:
                    field.Append(ch);
                    fieldStarted = true;
                    break;
            }
        }

        if (field.Length > 0 || row.Count > 0 || fieldStarted) EndRow();
        return rows;
    }
}
