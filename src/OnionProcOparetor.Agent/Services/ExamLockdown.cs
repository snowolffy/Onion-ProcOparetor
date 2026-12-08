namespace OnionProcOparetor.Agent.Services;

/// <summary>ข้อมูลที่ policy ต้องใช้ตัดสิน 1 process (แยกจาก System.Diagnostics.Process เพื่อให้เทสต์ด้วยรายการปลอมได้)</summary>
public sealed record ExamProcInfo(int Pid, string Name, string? Path, int SessionId);

public enum ExamProcVerdict
{
    Allow,
    Kill
}

/// <summary>
/// ตรรกะล้วนๆ ของ "ระหว่างสอบปิดอะไร" (M1-2, 2026-11-11 · P2-E1 13 พ.ย. เปลี่ยนเป็น forbidden-list) - ไม่แตะ process จริง
/// ไม่ log ไม่ยิง Server จึงเทสต์ได้ด้วยรายการ process ปลอม (ห้ามรัน kill จริงบนเครื่อง dev)
///
/// ระหว่างสอบนักเรียนไม่ใช้โปรแกรมอื่นเลย ทางออกจาก Exam Shell ถูกล็อกที่คีย์ลัด (ExamShell KeyLockHook)
/// Agent จึงปิดเฉพาะ "รายการห้าม" (เบราว์เซอร์ แชต remote) ส่วนอื่น (NetSupport client32, OneDrive,
/// Reboot Restore Rx ฯลฯ) ปล่อยไว้ทั้งหมด ไม่ต้องไล่ allow-list อีก
///
/// ลำดับตัดสิน:
/// 1. SessionId 0 (service/system) และ PID ของ Agent เอง/PID ≤ 4 = Allow
/// 2. process ของเราเอง (ชื่อขึ้นต้น OnionProcOparetor) = Allow
/// 3. NetSupport (client32 ฯลฯ) = Allow เสมอ (ห้ามปิดเด็ดขาด ครูใช้คุมห้อง)
/// 4. ชื่ออยู่ใน <see cref="ForbiddenNames"/> แต่ path อยู่ใต้ %SystemRoot% หรือ install root ของเรา = Allow
/// 5. ชื่ออยู่ใน <see cref="ForbiddenNames"/> = Kill
/// นอกนั้น = Allow
/// </summary>
public sealed class ExamProcessPolicy
{
    /// <summary>
    /// รายการห้ามที่ผู้ใช้ยืนยัน 13 พ.ย. 2569 (ชื่อ process ไม่มี .exe เทียบไม่สนตัวพิมพ์):
    /// เบราว์เซอร์ · แชต (LINE, Discord, Messenger, Telegram) · remote (AnyDesk, TeamViewer, RustDesk, Chrome Remote Desktop)
    /// </summary>
    public static readonly IReadOnlyList<string> ForbiddenNames = new[]
    {
        // เบราว์เซอร์ (msedgewebview2 ไม่อยู่ในรายการ เพราะหน้าต่างของเราอาจใช้)
        "chrome", "msedge", "firefox", "opera", "opera_gx", "brave",
        // แชต
        "line", "linelauncher", "discord", "messenger", "telegram",
        // remote
        "anydesk", "teamviewer", "teamviewer_service", "tv_w32", "tv_x64", "rustdesk",
        "remoting_host", "remote_assistance_host", "chromoting"
    };

    /// <summary>NetSupport School/Manager ที่ครูใช้อยู่ ห้ามปิด (ผู้ใช้ย้ำ 13 พ.ย.)</summary>
    private static readonly string[] NeverKillNames = { "client32", "pcicfgui", "pcictlui", "pcicl32", "nsscreenmonitor" };

    /// <summary>process ระบบที่ห้ามปิดแม้ Server ส่งมาในรายการ (P2-E6) - ชั้นที่สองต่อจาก NeverKillNames</summary>
    private static readonly string[] SystemNames =
    {
        "system", "idle", "registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "svchost",
        "dwm", "explorer", "fontdrvhost", "sihost", "taskhostw", "ctfmon", "conhost", "runtimebroker", "spoolsv",
        "msmpeng", "securityhealthservice", "searchhost", "startmenuexperiencehost", "shellexperiencehost",
        "shdtray", "shdservice"
    };

    private readonly HashSet<string> _forbidden;
    private readonly List<string> _protectedRoots = new();
    private readonly int _ownPid;

    /// <param name="forbiddenNames">
    /// รายการห้ามจาก Server (P2-E6) · null = ติดต่อ Server ไม่ได้/ยังไม่ตั้ง → ใช้ <see cref="ForbiddenNames"/> ฮาร์ดโค้ดสำรอง
    /// (list ว่าง = ครูล้างรายการ = ไม่ปิดอะไร) · ชื่อ NetSupport/ระบบ/ของเราถูกตัดทิ้งเสมอแม้อยู่ในรายการ
    /// </param>
    public ExamProcessPolicy(IEnumerable<string> protectedRoots, int ownPid, IEnumerable<string>? forbiddenNames = null)
    {
        _forbidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in forbiddenNames ?? ForbiddenNames)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var n = StripExe(raw.Trim());
            if (IsNeverKill(n)) continue;
            _forbidden.Add(n);
        }

        foreach (var root in protectedRoots)
        {
            if (!string.IsNullOrWhiteSpace(root))
            {
                // ปิดท้ายด้วย \ กัน "C:\Windows" ไปตรงกับ "C:\WindowsEvil\x.exe"
                _protectedRoots.Add(NormalizePath(root).TrimEnd('\\') + "\\");
            }
        }

        _ownPid = ownPid;
    }

    public ExamProcVerdict Evaluate(ExamProcInfo p) => Explain(p).Verdict;

    /// <summary>คืนทั้งคำตัดสินและเหตุผล (ไว้ log/เทสต์)</summary>
    public (ExamProcVerdict Verdict, string Reason) Explain(ExamProcInfo p)
    {
        if (p.SessionId == 0) return (ExamProcVerdict.Allow, "session0");
        if (p.Pid <= 4 || p.Pid == _ownPid) return (ExamProcVerdict.Allow, "self/system pid");

        var name = StripExe(p.Name);
        if (name.StartsWith("OnionProcOparetor", StringComparison.OrdinalIgnoreCase)) return (ExamProcVerdict.Allow, "ours");
        if (IsNeverKill(name)) return (ExamProcVerdict.Allow, "netsupport/system");

        if (!_forbidden.Contains(name)) return (ExamProcVerdict.Allow, "not forbidden");

        if (!string.IsNullOrWhiteSpace(p.Path))
        {
            var path = NormalizePath(p.Path);
            foreach (var root in _protectedRoots)
            {
                if (path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return (ExamProcVerdict.Allow, "protected root");
            }
        }

        return (ExamProcVerdict.Kill, "forbidden during exam");
    }

    /// <summary>NetSupport / process ระบบ / ของเราเอง - ห้ามปิดและห้ามอยู่ในรายการห้าม</summary>
    public static bool IsNeverKill(string name) =>
        NeverKillNames.Contains(name, StringComparer.OrdinalIgnoreCase)
        || SystemNames.Contains(name, StringComparer.OrdinalIgnoreCase)
        || name.StartsWith("OnionProcOparetor", StringComparison.OrdinalIgnoreCase);

    private static string StripExe(string s) =>
        s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? s[..^4] : s;

    private static string NormalizePath(string s) => s.Replace('/', '\\');
}

/// <summary>
/// ตัวจำกัดความถี่ของ event ที่ส่งขึ้น Server (ForbiddenProcess ฯลฯ) - process ที่ถูกเปิดซ้ำๆ จะไม่ท่วมตาราง ExamEvent
/// key เดียวกันส่งได้ครั้งเดียวต่อ <see cref="PerKeyInterval"/> และรวมทุก key ไม่เกิน <see cref="GlobalMaxPerMinute"/>/นาที
/// นาฬิกาฉีดได้เพื่อเทสต์
/// </summary>
public sealed class ExamEventThrottle
{
    public static readonly TimeSpan PerKeyInterval = TimeSpan.FromSeconds(60);
    public const int GlobalMaxPerMinute = 20;

    private readonly object _lock = new();
    private readonly Dictionary<string, DateTime> _lastByKey = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<DateTime> _recent = new();

    /// <summary>true = ส่งได้ (และบันทึกว่าส่งแล้ว)</summary>
    public bool TryAcquire(string key, DateTime nowUtc)
    {
        lock (_lock)
        {
            while (_recent.Count > 0 && nowUtc - _recent.Peek() >= TimeSpan.FromMinutes(1))
            {
                _recent.Dequeue();
            }

            if (_lastByKey.TryGetValue(key, out var last) && nowUtc - last < PerKeyInterval)
            {
                return false;
            }

            if (_recent.Count >= GlobalMaxPerMinute)
            {
                return false;
            }

            _lastByKey[key] = nowUtc;
            _recent.Enqueue(nowUtc);
            return true;
        }
    }

    /// <summary>ล้างความจำ (เริ่มรอบสอบใหม่)</summary>
    public void Reset()
    {
        lock (_lock)
        {
            _lastByKey.Clear();
            _recent.Clear();
        }
    }
}
