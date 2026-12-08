namespace OnionProcOparetor.RosterManager.Models;

/// <summary>ตรงกับ RosterEndpoints.ToPublicDto ฝั่ง Server (ไม่มี PasswordHash/PasswordSalt เด็ดขาด)</summary>
public class StudentDto
{
    public int Id { get; set; }
    public string StudentCode { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string? SchoolEmail { get; set; }
    public string ClassName { get; set; } = string.Empty;
    public bool MustChangePassword { get; set; }
    public int FailedLoginCount { get; set; }
    public bool IsLocked { get; set; }
    public bool IsDisabled { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime? LastLoginAt { get; set; }

    /// <summary>ป้ายสถานะตามลำดับความสำคัญเดียวกับตัวกรอง "สถานะบัญชี" ของ nf-roster</summary>
    public string StatusLabel =>
        IsDisabled ? "ปิดใช้งาน" :
        IsLocked ? "ถูกล็อก" :
        MustChangePassword ? "ยังไม่เปลี่ยนรหัส" :
        "ปกติ";

    /// <summary>กุญแจสถานะ (ตัวเดียวกับ ?status= ของ Server) - ใช้นับชิป/กรองฝั่ง client ให้ผลรวมตรงกันทุกที่
    /// (ลำดับความสำคัญเดียวกับ StatusLabel จึงแบ่งนักเรียนแต่ละคนอยู่ได้กลุ่มเดียวเท่านั้น)</summary>
    public string StatusKey =>
        IsDisabled ? "disabled" :
        IsLocked ? "locked" :
        MustChangePassword ? "mustchange" :
        "normal";

    /// <summary>ปุ่ม "ปลดล็อก" ท้ายแถวโผล่เฉพาะคนที่ถูกล็อก (และไม่ได้ปิดใช้งาน)</summary>
    public System.Windows.Visibility CanUnlockVisibility =>
        IsLocked && !IsDisabled ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;

    /// <summary>Tag ของ StatusBadge ใน Theme/Controls.xaml</summary>
    public string BadgeTag => StatusKey switch
    {
        "disabled" => "Offline",
        "locked" => "Danger",
        "mustchange" => "Warning",
        _ => "Online"
    };

    /// <summary>"ล็อกอินล่าสุด" แบบไทยสัมพัทธ์ เช่น "วันนี้ 08:12" / "เมื่อวาน 14:05" / "12 พ.ย. 10:30" / "ยังไม่เคย"</summary>
    public string LastLoginText => FormatRelative(LastLoginAt);

    /// <summary>สาเหตุ (คอลัมน์ของมุมมอง "ต้องดูแล") - Server ยังไม่เก็บเวลา/เครื่องที่ล็อก จึงใช้จำนวนครั้งที่ผิด +
    /// เวลาแก้ไขล่าสุดของบัญชี (UpdatedAt) เป็นค่าประมาณเวลาที่ล็อก (ระหว่างล็อกไม่มีอะไรแก้บัญชีนอกจากการปลดล็อก)</summary>
    public string CauseText =>
        IsDisabled ? "ปิดใช้งานบัญชี" :
        IsLocked ? $"กรอกรหัสผิด {FailedLoginCount} ครั้ง · {FormatRelative(UpdatedAt)}" :
        MustChangePassword ? "ยังไม่เคยเปลี่ยนรหัส" :
        "";

    private static readonly string[] ThaiMonths = { "ม.ค.", "ก.พ.", "มี.ค.", "เม.ย.", "พ.ค.", "มิ.ย.", "ก.ค.", "ส.ค.", "ก.ย.", "ต.ค.", "พ.ย.", "ธ.ค." };

    public static string FormatRelative(DateTime? utc)
    {
        if (utc is not { } value) return "ยังไม่เคย";
        var local = value.Kind == DateTimeKind.Local ? value : DateTime.SpecifyKind(value, DateTimeKind.Utc).ToLocalTime();
        var today = DateTime.Now.Date;
        var time = local.ToString("HH:mm");
        if (local.Date == today) return $"วันนี้ {time}";
        if (local.Date == today.AddDays(-1)) return $"เมื่อวาน {time}";
        var year = local.Year == today.Year ? "" : $" {local.Year + 543}";
        return $"{local.Day} {ThaiMonths[local.Month - 1]}{year} {time}";
    }
}

/// <summary>ชั้น/ห้อง + จำนวนคน - จาก GET /api/students/promote/preview (ใช้ซ้ำสำหรับ sidebar nf-roster ด้วย)</summary>
public class ClassCountDto
{
    public string ClassName { get; set; } = string.Empty;
    public int Count { get; set; }
}
