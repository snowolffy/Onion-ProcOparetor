using System.Globalization;

namespace OnionProcOparetor.OnlineConsole.Services;

/// <summary>
/// เวลาแบบไทย `12/11/69 14:32 น.` (วัน/เดือน/ปี พ.ศ. 2 หลัก) กฎเดียวกับ ThaiTime ของ WPF Console
/// (OnlineConsole อ้าง library ฝั่ง WPF ไม่ได้ จึงทำแยก) · เวลาจาก Server เป็น UTC แสดงเป็น UTC+7 เสมอ
/// ไม่ขึ้นกับ timezone ของมือถือ · Kind=Unspecified ถือว่าเป็น UTC · ไฟล์ส่งออกคงรูป ISO (ToExportIso)
/// </summary>
public static class ThaiTime
{
    private static readonly TimeSpan Offset = TimeSpan.FromHours(7);

    private static DateTime ToThai(DateTime value)
    {
        var utc = value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
        };
        return utc + Offset;
    }

    private static string Core(DateTime t, bool seconds)
    {
        var inv = CultureInfo.InvariantCulture;
        var yy = (t.Year + 543) % 100;
        var s = string.Create(inv, $"{t.Day:00}/{t.Month:00}/{yy:00} {t.Hour:00}:{t.Minute:00}");
        if (seconds) s += string.Create(inv, $":{t.Second:00}");
        return s + " น.";
    }

    /// <summary>12/11/69 14:32 น.</summary>
    public static string Format(DateTime value) => Core(ToThai(value), false);

    /// <summary>12/11/69 14:32:07 น. (ใช้ใน tooltip)</summary>
    public static string FormatWithSeconds(DateTime value) => Core(ToThai(value), true);

    public static string Format(DateTime? value) => value is { } v ? Format(v) : "-";

    /// <summary>รูปแบบสากลสำหรับไฟล์ส่งออก</summary>
    public static string ToExportIso(DateTime value) => ToThai(value).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
}
