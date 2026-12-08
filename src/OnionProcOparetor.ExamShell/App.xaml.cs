using System.Windows;
using System.Windows.Threading;
using OnionProcOparetor.ExamShell.Services;
using OnionProcOparetor.UI.Services;

namespace OnionProcOparetor.ExamShell;

public partial class App : Application
{
    // mutex ระดับ session (Local\) เหมือน AgentTray: AgentTray เปิด Shell ซ้ำได้ตามสัญญา แต่ต้องเหลือ instance เดียว
    private const string MutexName = @"Local\OnionProcOparetor.ExamShell.SingleInstance";
    private Mutex? _mutex;
    private KeyLockHook? _keyLock;

    public static ShellOptions Options { get; private set; } = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Options = ShellOptions.Parse(e.Args);
        if (Options.ClockSkewSeconds != 0) ExamClock.Source = new SkewedClockSource(Options.ClockSkewSeconds);

        if (!Options.Multi)
        {
            _mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
            if (!createdNew)
            {
                _mutex.Dispose();
                _mutex = null;
                Shutdown();
                return;
            }
        }

        // exception ที่ไม่ได้จัดการ: ไม่ปล่อยให้ Shell ตาย (จอสอบหาย) - กลืนแล้วไปต่อ เดี๋ยว timer ถัดไปซ่อมสถานะเอง
        DispatcherUnhandledException += (_, args) =>
        {
            System.Diagnostics.Debug.WriteLine($"ExamShell unhandled: {args.Exception}");
            args.Handled = true;
        };

        var window = new ShellWindow(Options);
        MainWindow = window;
        window.Show();

        // P2-E1: ล็อกคีย์ลัดที่ใช้ออกจากหน้าสอบ (Alt+Tab, Win, Alt+F4, Ctrl+Esc ฯลฯ) · โหมด --windowed (dev) ไม่ล็อก
        if (!Options.Windowed)
        {
            _keyLock = new KeyLockHook();
            _keyLock.Install();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _keyLock?.Dispose();
        try { _mutex?.ReleaseMutex(); } catch { /* ไม่ได้ถือ */ }
        _mutex?.Dispose();
        base.OnExit(e);
    }
}
