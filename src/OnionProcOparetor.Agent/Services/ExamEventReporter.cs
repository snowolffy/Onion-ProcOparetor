using System.Runtime.InteropServices;
using System.Text;

namespace OnionProcOparetor.Agent.Services;

/// <summary>
/// ส่งเหตุการณ์ระหว่างสอบขึ้น Server (POST /api/exam/agent/events) - M1-2, 2026-11-11
/// ForbiddenProcess มี throttle (ดู ExamEventThrottle) · ล้มเหลว = log แล้วทิ้ง (best-effort เหมือน SendLogAsync)
/// ไม่มีรอบสอบ/โมดูลปิด = ไม่ส่ง
/// </summary>
public sealed class ExamEventReporter
{
    private readonly ExamState _examState;
    private readonly ServerClient _serverClient;
    private readonly ILogger<ExamEventReporter> _logger;
    private readonly ExamEventThrottle _throttle = new();

    public ExamEventReporter(ExamState examState, ServerClient serverClient, ILogger<ExamEventReporter> logger)
    {
        _examState = examState;
        _serverClient = serverClient;
        _logger = logger;
    }

    public void ResetThrottle() => _throttle.Reset();

    /// <summary>throttleKey = null → ไม่จำกัดความถี่ (ใช้กับ event ที่เกิดไม่บ่อย เช่น ShellClosed)</summary>
    public async Task<bool> ReportAsync(string type, string? detail, string? throttleKey, CancellationToken ct)
    {
        var exam = _examState.Current;
        if (exam is null)
        {
            return false;
        }

        if (throttleKey is not null && !_throttle.TryAcquire(type + ":" + throttleKey, DateTime.UtcNow))
        {
            return false;
        }

        return await _serverClient.PostExamEventAsync(exam.RoundId, type, detail, ct);
    }
}

/// <summary>อ่าน path ของ process แบบเบา (QueryFullProcessImageName) - ไม่ต้องโหลดรายการ module เหมือน Process.MainModule</summary>
public static class NativeProcessPath
{
    private const uint ProcessQueryLimitedInformation = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder exeName, ref int size);

    /// <summary>null = อ่านไม่ได้ (process จบไปแล้ว/สิทธิ์ไม่พอ)</summary>
    public static string? TryGet(int pid)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (handle == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var sb = new StringBuilder(1024);
            var size = sb.Capacity;
            return QueryFullProcessImageName(handle, 0, sb, ref size) ? sb.ToString(0, size) : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }
}
