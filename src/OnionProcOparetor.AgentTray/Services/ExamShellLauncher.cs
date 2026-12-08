using System.Diagnostics;
using System.IO;
using Microsoft.Extensions.Configuration;

namespace OnionProcOparetor.AgentTray.Services;

/// <summary>
/// ดูแล Exam Shell ระหว่างรอบสอบ (M1-2, 2026-11-11): เปิดเมื่อ Agent แจ้งว่าเครื่องอยู่ในรอบสอบ, เปิดใหม่ถ้านักเรียนปิด
/// (รายงาน ShellClosed/ShellRestarted ผ่าน Agent), ปิดเมื่อออกจากรอบ
///
/// สัญญากับ M1-3: exe = &lt;install root&gt;\ExamShell\OnionProcOparetor.ExamShell.exe โดย install root คือพี่น้องของ
/// โฟลเดอร์ ClientTray ของ Tray นี้ · ไม่มี argument · Shell เป็น single-instance คุย Server เอง ·
/// process name = OnionProcOparetor.ExamShell (Agent อนุญาตเสมอระหว่างสอบ)
/// dev: ตั้ง ExamShell:Path ใน appsettings.json หรือ env ONION_EXAMSHELL_PATH เมื่อ ExamShell ไม่ได้อยู่ข้างๆ
///
/// ไม่เก็บอะไรลงดิสก์ (disk freeze) · ตัวนี้ไม่แตะ UI แค่จัดการ process จึงรันจาก thread ไหนก็ได้ ·
/// ส่วนที่ต้อง "ตัดสิน" (ควรเปิด/รายงานอะไร) อยู่ใน <see cref="Tick"/> แยกจาก Process จริงผ่าน <see cref="IShellProcessOps"/>
/// เพื่อเทสต์ด้วยของปลอมได้
/// </summary>
public sealed class ExamShellLauncher : IDisposable
{
    public const string ShellProcessName = "OnionProcOparetor.ExamShell";
    public const string ShellFolder = "ExamShell";
    public const string ShellExeName = "OnionProcOparetor.ExamShell.exe";

    /// <summary>หลังสั่งเปิดแล้วรอนานแค่ไหนก่อนนับว่า "เปิดไม่ขึ้น" (ลองใหม่)</summary>
    private static readonly TimeSpan LaunchGrace = TimeSpan.FromSeconds(10);

    /// <summary>exit code ที่ Shell ใช้บอกว่า "รอบจบ ปิดเองตามปกติ" (ตรงกับ ShellWindow.RoundEndedExitCode)</summary>
    public const int RoundEndedExitCode = 10;

    /// <summary>
    /// Shell ปิดตัวเองเพราะรอบจบ -> งดเปิดซ้ำช่วงนี้ (รอ Agent แจ้ง inactive ซึ่งช้ากว่า Shell อยู่รอบ poll) · เกินเวลานี้แล้วถ้า Agent ยังบอก active
    /// ก็เปิดใหม่ตามปกติ (กันรอบใหม่ที่ต่อทันทีไม่มี Shell)
    /// </summary>
    private static readonly TimeSpan RoundEndedHold = TimeSpan.FromSeconds(60);

    private readonly IShellProcessOps _ops;
    private readonly Func<DateTime> _clock;
    private readonly Func<string, string?, Task> _report;
    private readonly Action<bool> _onMissingChanged;
    private readonly object _lock = new();
    private CancellationTokenSource? _cts;

    private bool _active;
    private bool _wasRunning;
    private bool _everLaunched;
    private bool _closedReported;
    private DateTime _lastLaunchAt = DateTime.MinValue;
    private bool _missingShown;
    private DateTime _holdUntil = DateTime.MinValue;

    /// <param name="report">รายงานเหตุการณ์ไป Agent (type, detail) - ShellClosed / ShellRestarted / Note</param>
    /// <param name="onMissingChanged">true = ไม่พบ exe ของ Shell (ให้ App ขึ้นจอล็อก) · false = พบแล้ว/ออกจากรอบ (ปลดจอที่เราเปิด)</param>
    public ExamShellLauncher(IShellProcessOps ops, Func<DateTime> clock, Func<string, string?, Task> report, Action<bool> onMissingChanged)
    {
        _ops = ops;
        _clock = clock;
        _report = report;
        _onMissingChanged = onMissingChanged;
    }

    public bool Active
    {
        get { lock (_lock) { return _active; } }
    }

    /// <summary>เรียกเมื่อ Agent แจ้งสถานะรอบสอบ (push/pull) - idempotent</summary>
    public async Task SetActiveAsync(bool active)
    {
        bool changedToInactive;
        lock (_lock)
        {
            if (_active == active)
            {
                return;
            }

            changedToInactive = !active;
            _active = active;
            if (active)
            {
                _wasRunning = false;
                _everLaunched = false;
                _closedReported = false;
                _lastLaunchAt = DateTime.MinValue;
                _holdUntil = DateTime.MinValue;
                _ops.ClearRoundEnded();
            }
        }

        if (changedToInactive)
        {
            _ops.CloseShell();
            SetMissing(false);
        }
        else
        {
            await TickAsync(); // เปิดทันที ไม่ต้องรอ timer
        }
    }

    /// <summary>เริ่ม loop ตรวจทุก 2 วินาที (เปิดใหม่ถ้าถูกปิด)</summary>
    public void Start()
    {
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(2), ct);
                    await TickAsync();
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    TrayDiagnostics.Log($"ExamShellLauncher tick ผิดพลาด: {ex.Message}");
                }
            }
        }, ct);
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
    }

    /// <summary>
    /// หนึ่งรอบการตัดสินใจ (เรียกตรงๆ จากเทสต์ได้):
    /// ไม่ active → ไม่ทำอะไร · มี Shell รันอยู่ → จำไว้ว่ารันอยู่ · ไม่รันแต่เคยรัน → รายงาน ShellClosed แล้วเปิดใหม่
    /// + ShellRestarted · ไม่รันและไม่เคยเปิด/เพิ่งเปิดเกิน grace → เปิด · ไม่พบ exe → แจ้ง missing (ไม่ crash)
    /// </summary>
    public async Task TickAsync()
    {
        lock (_lock)
        {
            if (!_active)
            {
                return;
            }
        }

        var now = _clock();
        if (_ops.IsShellRunning())
        {
            lock (_lock)
            {
                _wasRunning = true;
                _closedReported = false;
            }

            SetMissing(false);
            return;
        }

        // Shell ปิดตัวเองเพราะรอบจบ (exit code 10): ไม่ใช่ถูกนักเรียนปิด -> ไม่รายงาน ShellClosed ไม่เปิดซ้ำ (แก้ Pilot 2 ข้อ 2: กระพริบ ~5 ครั้ง)
        bool held;
        lock (_lock)
        {
            if (_holdUntil == DateTime.MinValue && _ops.ShellEndedRound)
            {
                _holdUntil = now + RoundEndedHold;
                _wasRunning = false;
                _closedReported = true;
                TrayDiagnostics.Log("ExamShellLauncher: Shell ปิดเพราะรอบจบ - งดเปิดซ้ำจนกว่า Agent จะแจ้งออกจากรอบ");
            }

            held = _holdUntil != DateTime.MinValue && now < _holdUntil;
            if (_holdUntil != DateTime.MinValue && !held)
            {
                _holdUntil = DateTime.MinValue; // หมดเวลางด: ถ้า Agent ยังบอก active ก็เปิดใหม่
                _ops.ClearRoundEnded();
            }
        }

        if (held)
        {
            return;
        }

        bool wasRunning, everLaunched, closedReported;
        DateTime lastLaunch;
        lock (_lock)
        {
            wasRunning = _wasRunning;
            everLaunched = _everLaunched;
            closedReported = _closedReported;
            lastLaunch = _lastLaunchAt;
        }

        if (wasRunning && !closedReported)
        {
            lock (_lock) { _closedReported = true; _wasRunning = false; }
            await SafeReport("ShellClosed", "Exam Shell ถูกปิดระหว่างสอบ");
        }
        else if (!wasRunning && everLaunched && now - lastLaunch < LaunchGrace)
        {
            return; // เพิ่งสั่งเปิด รอให้ process โผล่ก่อน
        }

        var exe = _ops.ResolveShellExe();
        if (exe is null)
        {
            if (!_missingShown)
            {
                TrayDiagnostics.Log("ExamShellLauncher: ไม่พบ OnionProcOparetor.ExamShell.exe - คงการล็อกไว้ (จอล็อก)");
                await SafeReport("Note", "ไม่พบ Exam Shell บนเครื่องนี้ (ExamShell\\OnionProcOparetor.ExamShell.exe)");
            }

            SetMissing(true);
            return;
        }

        SetMissing(false);
        var ok = _ops.LaunchShell(exe);
        lock (_lock)
        {
            _lastLaunchAt = now;
            _everLaunched = true;
        }

        if (!ok)
        {
            TrayDiagnostics.Log($"ExamShellLauncher: เปิด {exe} ไม่สำเร็จ (จะลองใหม่)");
            return;
        }

        if (closedReported || wasRunning)
        {
            await SafeReport("ShellRestarted", "Tray เปิด Exam Shell ใหม่หลังถูกปิด");
        }
        else
        {
            TrayDiagnostics.Log($"ExamShellLauncher: เปิด Exam Shell ({exe})");
        }
    }

    private void SetMissing(bool missing)
    {
        bool changed;
        lock (_lock)
        {
            changed = _missingShown != missing;
            _missingShown = missing;
        }

        if (changed)
        {
            _onMissingChanged(missing);
        }
    }

    private async Task SafeReport(string type, string detail)
    {
        try
        {
            await _report(type, detail);
        }
        catch
        {
            // รายงานไม่ได้ก็ปล่อย - ไม่กระทบการล็อก
        }
    }
}

/// <summary>การแตะ process จริงของ Exam Shell - แยกออกมาให้เทสต์ด้วยของปลอม</summary>
public interface IShellProcessOps
{
    bool IsShellRunning();

    /// <summary>path เต็มของ exe หรือ null ถ้าไม่มีไฟล์</summary>
    string? ResolveShellExe();

    bool LaunchShell(string exePath);

    /// <summary>true = Shell ที่เราเปิดไว้ออกด้วย exit code "รอบจบ" (<see cref="ExamShellLauncher.RoundEndedExitCode"/>)</summary>
    bool ShellEndedRound { get; }

    void ClearRoundEnded();

    /// <summary>ปิด Shell ที่รันอยู่ (สุภาพก่อน แล้วค่อยบังคับ)</summary>
    void CloseShell();
}

public sealed class RealShellProcessOps : IShellProcessOps
{
    private Process? _lastProc;

    public bool ShellEndedRound
    {
        get
        {
            try
            {
                return _lastProc is { HasExited: true } p && p.ExitCode == ExamShellLauncher.RoundEndedExitCode;
            }
            catch
            {
                return false;
            }
        }
    }

    public void ClearRoundEnded()
    {
        _lastProc?.Dispose();
        _lastProc = null;
    }

    public bool IsShellRunning() => FindShellProcesses().Count > 0;

    public string? ResolveShellExe()
    {
        // 1) ข้างๆ โฟลเดอร์ ClientTray: <install root>\ExamShell\...
        var trayDir = AppContext.BaseDirectory.TrimEnd('\\', '/');
        var installRoot = Path.GetDirectoryName(trayDir);
        if (installRoot is not null)
        {
            var candidate = Path.Combine(installRoot, ExamShellLauncher.ShellFolder, ExamShellLauncher.ShellExeName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        // 2) dev fallback: ONION_EXAMSHELL_PATH หรือ ExamShell:Path ใน appsettings.json
        var fromEnv = Environment.GetEnvironmentVariable("ONION_EXAMSHELL_PATH");
        if (!string.IsNullOrWhiteSpace(fromEnv) && File.Exists(fromEnv))
        {
            return fromEnv;
        }

        try
        {
            var config = new ConfigurationBuilder()
                .SetBasePath(AppContext.BaseDirectory)
                .AddJsonFile("appsettings.json", optional: true)
                .Build();
            var configured = config["ExamShell:Path"];
            if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
            {
                return configured;
            }
        }
        catch
        {
            // appsettings อ่านไม่ได้ = ข้าม
        }

        return null;
    }

    public bool LaunchShell(string exePath)
    {
        try
        {
            var p = Process.Start(new ProcessStartInfo
            {
                FileName = exePath,
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory,
                UseShellExecute = false
            });
            _lastProc?.Dispose();
            _lastProc = p; // เก็บไว้อ่าน exit code ตอนออก (Shell ส่ง 10 = รอบจบ) · ไม่ใช้ event เพื่อไม่ให้ race กับ tick
            return true;
        }
        catch (Exception ex)
        {
            TrayDiagnostics.Log($"เปิด Exam Shell ไม่สำเร็จ: {ex.Message}");
            return false;
        }
    }

    public void CloseShell()
    {
        foreach (var p in FindShellProcesses())
        {
            try
            {
                if (!p.CloseMainWindow() || !p.WaitForExit(3000))
                {
                    p.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // ปิดไปแล้ว/สิทธิ์ไม่พอ
            }
            finally
            {
                p.Dispose();
            }
        }
    }

    /// <summary>เฉพาะ process ใน session ของผู้ใช้ที่ Tray นี้รันอยู่ (ไม่ใช่ของ session อื่น)</summary>
    private static List<Process> FindShellProcesses()
    {
        var mySession = Process.GetCurrentProcess().SessionId;
        var result = new List<Process>();
        foreach (var p in Process.GetProcessesByName(ExamShellLauncher.ShellProcessName))
        {
            if (p.SessionId == mySession)
            {
                result.Add(p);
            }
            else
            {
                p.Dispose();
            }
        }

        return result;
    }
}
