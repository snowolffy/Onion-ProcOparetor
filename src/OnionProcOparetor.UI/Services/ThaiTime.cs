using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace OnionProcOparetor.UI.Services;

/// <summary>
/// P2-U1: รูปแบบเวลาไทยกลางของทุกโปรแกรม WPF - <c>12/11/69 14:32 น.</c> (วัน/เดือน/ปี พ.ศ. 2 หลัก)
/// ชี้ค้างเห็นวินาที (<c>12/11/69 14:32:05 น.</c>) · ไฟล์ส่งออก (CSV/Excel) ใช้ <see cref="ToExportIso"/>
/// ซึ่งเป็น ISO สากล ไม่อย่างนั้น Excel เรียงลำดับผิด
///
/// ค่าที่รับ: <c>DateTimeOffset</c> ใช้ตรงๆ · <c>DateTime</c> Kind=Utc/Unspecified ถือว่าเป็น UTC (Server เก็บ UTC
/// ทั้งหมด) · Kind=Local แปลงจากเวลาเครื่อง · แล้วแสดงที่ UTC+7 เสมอ (ไทยไม่มี DST จึงใช้ offset ตายตัว
/// ได้ ไม่ต้องพึ่ง TimeZoneInfo ที่เครื่องอาจไม่มี) · ค่าตั้ง "เวลาไทย / UTC" ในหน้าตั้งค่าของ Console
/// ยังเป็นเรื่องของ Console เอง
/// OnlineConsole อ้าง library นี้ไม่ได้ - ให้ทำ helper แยกตามกฎเดียวกันใน P2-O1
/// </summary>
public static class ThaiTime
{
    private static readonly TimeSpan ThaiOffset = TimeSpan.FromHours(7);
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static DateTimeOffset ToThai(DateTimeOffset value) => value.ToOffset(ThaiOffset);

    public static DateTimeOffset ToThai(DateTime value)
    {
        var utc = value.Kind == DateTimeKind.Local ? value.ToUniversalTime()
            : DateTime.SpecifyKind(value, DateTimeKind.Utc);
        return new DateTimeOffset(utc).ToOffset(ThaiOffset);
    }

    /// <summary><c>12/11/69 14:32 น.</c></summary>
    public static string Format(DateTimeOffset value) => Build(ToThai(value), seconds: false);
    public static string Format(DateTime value) => Build(ToThai(value), seconds: false);

    /// <summary><c>12/11/69 14:32:05 น.</c> - ใช้เป็น tooltip</summary>
    public static string FormatWithSeconds(DateTimeOffset value) => Build(ToThai(value), seconds: true);
    public static string FormatWithSeconds(DateTime value) => Build(ToThai(value), seconds: true);

    /// <summary>สำหรับไฟล์ส่งออก: <c>2026-11-12 14:32:05</c> (เวลาไทย ISO · Excel เรียง/อ่านเป็นวันที่ได้)</summary>
    public static string ToExportIso(DateTimeOffset value) => ToThai(value).ToString("yyyy-MM-dd HH:mm:ss", Inv);
    public static string ToExportIso(DateTime value) => ToThai(value).ToString("yyyy-MM-dd HH:mm:ss", Inv);

    private static string Build(DateTimeOffset t, bool seconds)
    {
        var yy = ((t.Year + 543) % 100).ToString("00", Inv);
        var time = seconds ? t.ToString("HH:mm:ss", Inv) : t.ToString("HH:mm", Inv);
        return t.ToString("dd", Inv) + "/" + t.ToString("MM", Inv) + "/" + yy + " " + time + " น.";
    }

    /// <summary>รับ DateTime / DateTimeOffset / string ISO · คืน null ถ้าแปลงไม่ได้</summary>
    public static DateTimeOffset? Coerce(object? value) => value switch
    {
        DateTimeOffset dto => dto,
        DateTime dt => ToThai(dt),
        string s when DateTimeOffset.TryParse(s, Inv, DateTimeStyles.AssumeUniversal, out var p) => p,
        _ => null
    };

    // ---- attached property: <TextBlock svc:ThaiTime.Value="{Binding At}"/> = ข้อความเวลาไทย + tooltip วินาที ----
    public static readonly DependencyProperty ValueProperty = DependencyProperty.RegisterAttached(
        "Value", typeof(object), typeof(ThaiTime), new PropertyMetadata(null, OnValueChanged));

    public static object? GetValue(DependencyObject d) => d.GetValue(ValueProperty);
    public static void SetValue(DependencyObject d, object? value) => d.SetValue(ValueProperty, value);

    private static void OnValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock tb)
        {
            return;
        }

        var t = Coerce(e.NewValue);
        tb.Text = t is null ? "" : Format(t.Value);
        tb.ToolTip = t is null ? null : FormatWithSeconds(t.Value);
    }
}

/// <summary>
/// ตัวแปลงสำหรับ Binding ใน DataGrid column/tooltip · ConverterParameter="seconds" = แบบมีวินาที
/// (declare ไว้แล้วใน Theme/Components.xaml เป็น key ThaiTimeConverter / ThaiTimeSecondsConverter)
/// </summary>
public sealed class ThaiTimeConverter : IValueConverter
{
    public bool Seconds { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var t = ThaiTime.Coerce(value);
        if (t is null)
        {
            return "";
        }

        var withSeconds = Seconds || string.Equals(parameter as string, "seconds", StringComparison.OrdinalIgnoreCase);
        return withSeconds ? ThaiTime.FormatWithSeconds(t.Value) : ThaiTime.Format(t.Value);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
