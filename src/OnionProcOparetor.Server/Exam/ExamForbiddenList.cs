using System.Text.Json;

namespace OnionProcOparetor.Server.Exam;

/// <summary>
/// รายการโปรแกรมต้องห้ามระหว่างสอบ (P2-E6) - ค่าเริ่มต้น + กฎ "ห้ามอยู่ในรายการเด็ดขาด"
/// ต้องตรงกับ Agent (ExamProcessPolicy.ForbiddenNames / NeverKillNames) · Agent บังคับซ้ำอีกชั้นเสมอ
/// </summary>
public static class ExamForbiddenList
{
    public static readonly string[] Defaults =
    {
        "chrome", "msedge", "firefox", "opera", "opera_gx", "brave",
        "line", "linelauncher", "discord", "messenger", "telegram",
        "anydesk", "teamviewer", "teamviewer_service", "tv_w32", "tv_x64", "rustdesk",
        "remoting_host", "remote_assistance_host", "chromoting"
    };

    /// <summary>ค่า seed ใน migration (JSON เดียวกับ Defaults)</summary>
    public const string DefaultsJson =
        "[\"chrome\",\"msedge\",\"firefox\",\"opera\",\"opera_gx\",\"brave\",\"line\",\"linelauncher\",\"discord\",\"messenger\",\"telegram\"," +
        "\"anydesk\",\"teamviewer\",\"teamviewer_service\",\"tv_w32\",\"tv_x64\",\"rustdesk\",\"remoting_host\",\"remote_assistance_host\",\"chromoting\"]";

    /// <summary>NetSupport (ครูใช้คุมห้อง) · process ระบบ · ของเราเอง - ใส่ในรายการไม่ได้</summary>
    private static readonly HashSet<string> Protected = new(StringComparer.OrdinalIgnoreCase)
    {
        "client32", "pcicfgui", "pcictlui", "pcicl32", "nsscreenmonitor",
        "system", "idle", "registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "svchost",
        "dwm", "explorer", "fontdrvhost", "sihost", "taskhostw", "ctfmon", "conhost", "runtimebroker", "spoolsv",
        "msmpeng", "securityhealthservice", "searchhost", "startmenuexperiencehost", "shellexperiencehost",
        "shdtray", "shdservice"
    };

    public const int MaxEntries = 200;

    /// <summary>ชื่อที่ใส่ไม่ได้ (ปกป้อง) - ใช้ทั้ง reject ตอน PUT และกรองตอนส่ง poll</summary>
    public static bool IsProtected(string name) =>
        Protected.Contains(name) || name.StartsWith("OnionProcOparetor", StringComparison.OrdinalIgnoreCase);

    /// <summary>ทำความสะอาดชื่อ: trim, ตัด path/.exe, lower · คืน null ถ้าว่างหรือมีอักขระแปลก</summary>
    public static string? Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = raw.Trim().Replace('/', '\\');
        var i = s.LastIndexOf('\\');
        if (i >= 0) s = s[(i + 1)..];
        if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
        s = s.Trim().ToLowerInvariant();
        if (s.Length == 0 || s.Length > 64) return null;
        foreach (var c in s)
            if (!(char.IsLetterOrDigit(c) || c is '_' or '-' or '.' or ' ' or '+')) return null;
        return s;
    }

    public static List<string> Parse(string? json)
    {
        try { return JsonSerializer.Deserialize<List<string>>(json ?? "[]") ?? new(); }
        catch (JsonException) { return new(); }
    }

    public static string Serialize(IEnumerable<string> names) => JsonSerializer.Serialize(names);

    /// <summary>รายการที่ส่งให้ Agent: ตัดชื่อปกป้องทิ้งอีกชั้น (เผื่อมีในไฟล์ DB เก่า)</summary>
    public static List<string> ForAgent(string? json) =>
        Parse(json).Select(Normalize).Where(n => n is not null && !IsProtected(n!)).Select(n => n!).Distinct().ToList();
}
