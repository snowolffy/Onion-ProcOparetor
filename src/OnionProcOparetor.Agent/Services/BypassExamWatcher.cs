using OnionProcOparetor.Agent.Models;

namespace OnionProcOparetor.Agent.Services;

/// <summary>
/// Staff session (bypass) vs สอบ (M1-7, ผู้ใช้ตัดสิน 11 พ.ย.): ระหว่าง bypass Agent ไม่คุย Server เลย ยกเว้นข้อนี้ -
/// ทุก <see cref="CheckInterval"/> ถามเฉพาะ GET /api/exam/agent/current (ไม่รายงาน ไม่ประมวลผลอื่น)
/// เจอรอบสอบ = อัปเดต ExamState + ปิด Staff session ผ่านทางเดียวกับการปิด bypass ปกติ (BypassCoordinator → tray เห็นจาก /status)
/// ถามไม่ได้/ไม่มีรอบ = ไม่ทำอะไร (Staff session อยู่ต่อ)
/// รับ delegate แทน service จริงเพื่อให้ทดสอบด้วย harness ได้
/// </summary>
public sealed class BypassExamWatcher
{
    public static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(20);

    private readonly Func<CancellationToken, Task<ExamDto?>> _fetchCurrentExam;
    private readonly Func<Task> _endBypass;
    private readonly ExamState _examState;
    private readonly AgentBypassState _bypassState;
    private readonly ILogger _logger;

    public BypassExamWatcher(Func<CancellationToken, Task<ExamDto?>> fetchCurrentExam, Func<Task> endBypass,
        ExamState examState, AgentBypassState bypassState, ILogger logger)
    {
        _fetchCurrentExam = fetchCurrentExam;
        _endBypass = endBypass;
        _examState = examState;
        _bypassState = bypassState;
        _logger = logger;
    }

    /// <returns>true = ปิด Staff session แล้ว (ผู้เรียกวนไป poll ปกติทันที)</returns>
    public async Task<bool> CheckAsync(CancellationToken ct)
    {
        if (!_bypassState.IsBypassed) return true;
        var exam = await _fetchCurrentExam(ct);
        if (exam is null) return false;

        _examState.Update(exam, DateTime.UtcNow);
        await _endBypass();
        if (_bypassState.IsBypassed)
        {
            // ปิดไม่สำเร็จ (ไม่ควรเกิด) - ถอยกลับให้ล็อกสอบทำงานผ่าน poll ปกติไม่ได้ เพราะยัง bypass → ลองใหม่รอบหน้า
            _logger.LogWarning("พบรอบสอบ {RoundId} ระหว่าง Staff session แต่ปิด bypass ไม่สำเร็จ - ลองใหม่รอบหน้า", exam.RoundId);
            return false;
        }

        _logger.LogWarning("เครื่องนี้ถูกเรียกเข้ารอบสอบ {RoundId} ระหว่าง Staff session - ปิด Staff session และเข้าโหมดล็อกสอบ", exam.RoundId);
        return true;
    }
}
