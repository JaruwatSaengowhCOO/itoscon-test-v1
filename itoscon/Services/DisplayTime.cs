namespace itoscon.Services;

// เวลาใน DB เก็บเป็น UTC แปลงเป็นเวลาไทยตอนแสดงผล (server ใน Docker เป็น UTC)
public static class DisplayTime
{
    private static readonly TimeZoneInfo Bangkok = FindBangkok();

    public static string Format(DateTime utc) => ToLocal(utc).ToString("dd/MM/yyyy HH:mm");

    public static DateTime ToLocal(DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Bangkok);

    private static TimeZoneInfo FindBangkok()
    {
        // .NET 6+ รู้จักชื่อ IANA ทั้งบน Linux และ Windows; สำรองด้วยชื่อแบบ Windows
        foreach (var id in new[] { "Asia/Bangkok", "SE Asia Standard Time" })
        {
            if (TimeZoneInfo.TryFindSystemTimeZoneById(id, out var tz)) return tz;
        }
        return TimeZoneInfo.CreateCustomTimeZone("UTC+7", TimeSpan.FromHours(7), "UTC+7", "UTC+7");
    }
}
