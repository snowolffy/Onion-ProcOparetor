using System.Diagnostics;
using System.Runtime.InteropServices;

namespace OnionProcOparetor.UI.Services;

/// <summary>
/// ตรรกะล้วนๆ ว่าคีย์ไหนต้องกลืน (P2-E1, ย้ายมา UI ใน P3-C1 ให้ Exam Shell และจอ sign-in ของ AgentTray ใช้ตัวเดียวกัน)
/// แยกจาก hook เพื่อเทสต์ด้วยค่าปลอมได้ ไม่ต้องกดคีย์จริง
/// กัน: ปุ่ม Windows (ซ้าย/ขวา รวมคีย์ผสมทุกตัว เช่น Win+D, Win+R, Win+X, Win+E, Win+Tab), Alt+Tab, Alt+Esc, Alt+F4, Alt+Space,
///      Ctrl+Esc (Start), Ctrl+Shift+Esc (Task Manager)
/// กันไม่ได้ด้วย hook: Ctrl+Alt+Del และ Win+L (ระบบกันไว้ ไม่ส่งให้ hook) - ต้องปิดด้วยนโยบายระดับเครื่อง
/// </summary>
public static class KeyLockPolicy
{
    public const int VK_TAB = 0x09;
    public const int VK_ESCAPE = 0x1B;
    public const int VK_SPACE = 0x20;
    public const int VK_F4 = 0x73;
    public const int VK_LWIN = 0x5B;
    public const int VK_RWIN = 0x5C;

    /// <summary>
    /// true = กลืนคีย์นี้ (ไม่ส่งต่อให้ระบบ/แอปอื่น)
    /// winDown = ปุ่ม Win ถูกกดค้างอยู่ (hook ติดตามเอง) - กลืนทุกคีย์ที่มากับ Win กัน Win+X/R/E/D/Tab ที่ explorer จัดการเอง
    /// แม้ Win ลงมาก่อนติดตั้ง hook หรือ explorer เห็น Win ผ่านทางอื่น
    /// </summary>
    public static bool ShouldBlock(int vkCode, bool altDown, bool ctrlDown, bool winDown = false)
    {
        if (vkCode == VK_LWIN || vkCode == VK_RWIN) return true;
        if (winDown) return true;
        if (altDown && (vkCode == VK_TAB || vkCode == VK_ESCAPE || vkCode == VK_F4 || vkCode == VK_SPACE)) return true;
        if (ctrlDown && vkCode == VK_ESCAPE) return true; // Ctrl+Esc และ Ctrl+Shift+Esc
        return false;
    }
}

/// <summary>
/// ติดตามว่า Win กดค้างอยู่ไหมจากเหตุการณ์ที่ hook เห็นเอง (GetAsyncKeyState ไม่เชื่อถือได้เมื่อ hook กลืนคีย์ Win)
/// กันค้าง: ถ้าไม่เห็น Win keydown/repeat เกิน StaleMs ถือว่าปล่อยแล้ว (keyup หาย) - ผู้ใช้จะไม่ถูกล็อกพิมพ์ไม่ได้
/// (Win ค้างจริงจะส่ง keydown ซ้ำตลอด จึงต่ออายุเอง)
/// </summary>
public sealed class WinKeyTracker
{
    public const long StaleMs = 1500;
    private bool _lDown, _rDown;
    private long _lastWinEventMs;

    public void Update(int vkCode, bool isDown, long nowMs)
    {
        if (vkCode != KeyLockPolicy.VK_LWIN && vkCode != KeyLockPolicy.VK_RWIN) return;
        if (vkCode == KeyLockPolicy.VK_LWIN) _lDown = isDown; else _rDown = isDown;
        _lastWinEventMs = nowMs;
    }

    public bool IsDown(long nowMs)
    {
        if (!_lDown && !_rDown) return false;
        if (nowMs - _lastWinEventMs > StaleMs)
        {
            _lDown = _rDown = false;
            return false;
        }
        return true;
    }
}

/// <summary>
/// low-level keyboard hook (WH_KEYBOARD_LL) - ต้องอยู่ในโปรเซสที่รันใน user session
/// (Agent เป็น service ใน session 0 ติดตั้ง hook กับ desktop ของนักเรียนไม่ได้) ต้องเรียก Install บน UI thread
/// ที่มี message loop (WPF Dispatcher) · delegate ถูกถือไว้ไม่ให้ GC เก็บ
/// ผู้ใช้: Exam Shell (ตลอดการสอบ, ไม่ใช้ใน --windowed) และ AgentTray ตอนจอ sign-in นักเรียนแสดงอยู่เท่านั้น
/// ผู้เรียกต้อง Dispose เสมอ (try/finally หรือ Closed) · callback กลืน exception เองแล้วส่งต่อคีย์ ไม่ให้ hook พังกลางทาง
/// </summary>
public sealed class KeyLockHook : IDisposable
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_KEYUP = 0x0101;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int WM_SYSKEYUP = 0x0105;
    private const int VK_CONTROL = 0x11;
    private const uint LLKHF_ALTDOWN = 0x20;

    private delegate nint LowLevelKeyboardProc(int nCode, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public nint dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, nint hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(nint hhk);

    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint hhk, int nCode, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandle(string? lpModuleName);

    private readonly LowLevelKeyboardProc _proc;
    private readonly WinKeyTracker _win = new();
    private nint _hook;

    public KeyLockHook()
    {
        _proc = HookCallback;
    }

    public bool IsInstalled => _hook != 0;

    /// <summary>จำนวนคีย์ที่กลืนไปแล้ว (ไว้ตรวจ/ทดสอบ)</summary>
    public int BlockedCount { get; private set; }

    public bool Install()
    {
        if (_hook != 0) return true;
        try
        {
            using var cur = Process.GetCurrentProcess();
            using var mod = cur.MainModule;
            _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(mod?.ModuleName), 0);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"KeyLockHook install failed: {ex.Message}");
            _hook = 0;
        }
        return _hook != 0;
    }

    private nint HookCallback(int nCode, nint wParam, nint lParam)
    {
        try
        {
            if (nCode >= 0)
            {
                var msg = (int)wParam;
                if (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN || msg == WM_KEYUP || msg == WM_SYSKEYUP)
                {
                    var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                    var down = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
                    var now = Environment.TickCount64;
                    _win.Update((int)k.vkCode, down, now);
                    var alt = (k.flags & LLKHF_ALTDOWN) != 0;
                    var ctrl = (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;
                    if (KeyLockPolicy.ShouldBlock((int)k.vkCode, alt, ctrl, _win.IsDown(now)))
                    {
                        if (down) BlockedCount++;
                        return 1; // กลืน
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"KeyLockHook callback failed: {ex.Message}");
        }
        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_hook != 0)
        {
            try { UnhookWindowsHookEx(_hook); } catch { /* ถอดไม่ได้ก็ไม่ให้ลาม */ }
            _hook = 0;
        }
    }
}
