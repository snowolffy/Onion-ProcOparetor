using OnionProcOparetor.Agent.Models;

namespace OnionProcOparetor.Agent.Services;

/// <summary>
/// สถานะ "รอบสอบ" ปัจจุบันของเครื่องนี้ (M1-2, 2026-11-11) แทน ExamModeState เดิม (WP2-2)
///
/// เก็บใน memory ของ Agent เท่านั้น (disk freeze) - Agent restart/เครื่องรีบูต = ว่าง = กลับกฎปกติ
/// จนกว่า poll แรกจะบอกว่ายังอยู่ในรอบสอบ (ตรงกับ roadmap "Server ล่ม + เครื่องรีบูต = กฎปกติ")
///
/// กติกา:
/// - <see cref="Update"/> เรียกเฉพาะตอน poll "สำเร็จ" · null = Server บอกว่าออกจากรอบแล้ว (จบรอบ/เอาเครื่องออก/
///   โมดูลปิด) → ปล่อยเครื่องทันที · Server ติดต่อไม่ได้ = ไม่เรียก = คงสถานะล่าสุดไว้ (ล็อกต่อ)
/// - <see cref="LockdownActive"/> ไม่ดู bypass (Staff session) และไม่ดูสวิตช์ enforcement ทั้งระบบ - การสอบชนะ
///   ทั้งสองอย่าง ออกได้ด้วยการที่ exam กลายเป็น null หรือรหัสฉุกเฉินเท่านั้น
/// - เวลาหมดคำนวณด้วยนาฬิกาเครื่องนี้: endsAtUtc - (serverNowUtc - เวลาเครื่องตอนรับ) เพื่อไม่ให้พึ่งว่า
///   นาฬิกาเครื่องกับ Server ตรงกัน และยังนับต่อได้แม้ Server ล่มกลางรอบ
/// </summary>
public sealed class ExamState
{
    public const string ModuleKey = "exam";

    private readonly object _lock = new();
    private readonly ClientState _clientState;
    private readonly EmergencyCodeService _emergencyCode;
    private ExamDto? _exam;
    private DateTime? _endsAtLocalUtc;

    public ExamState(ClientState clientState, EmergencyCodeService emergencyCode)
    {
        _clientState = clientState;
        _emergencyCode = emergencyCode;
    }

    /// <summary>รอบสอบล่าสุดที่ Server บอก (ไม่สนใจสวิตช์โมดูล/รหัสฉุกเฉิน)</summary>
    public ExamDto? Current
    {
        get { lock (_lock) { return _exam; } }
    }

    /// <summary>
    /// true = ต้องล็อกเครื่องตอนนี้: มีรอบสอบ + โมดูล exam เปิด + ไม่ได้ปลดด้วยรหัสฉุกเฉิน
    /// (ไม่ผูกกับ bypass/IsEnabled โดยตั้งใจ)
    /// </summary>
    public bool LockdownActive =>
        Current is not null
        && _clientState.Modules.IsEnabled(ModuleKey)
        && !_emergencyCode.IsUnlockActive;

    /// <summary>เวลาหมดตามนาฬิกาเครื่องนี้ (UTC) - null = ยังไม่เริ่ม (Lobby) หรือไม่มีรอบ</summary>
    public DateTime? EndsAtLocalUtc
    {
        get { lock (_lock) { return _endsAtLocalUtc; } }
    }

    /// <summary>เลยเวลาแล้วหรือยัง ตามนาฬิกาเครื่องนี้</summary>
    public bool IsTimeUp(DateTime nowUtc)
    {
        lock (_lock) { return _endsAtLocalUtc.HasValue && nowUtc >= _endsAtLocalUtc.Value; }
    }

    /// <summary>เรียกทุกครั้งที่ poll สำเร็จ - exam เป็น null = ปล่อยเครื่อง</summary>
    public void Update(ExamDto? exam, DateTime localNowUtc)
    {
        lock (_lock)
        {
            _exam = exam;
            if (exam?.EndsAtUtc is { } ends)
            {
                // offset = เวลา Server - เวลาเครื่องตอนรับ · ไม่มี serverNow = สมมติว่านาฬิกาตรงกัน
                var offset = exam.ServerNowUtc is { } serverNow ? serverNow - localNowUtc : TimeSpan.Zero;
                _endsAtLocalUtc = ends - offset;
            }
            else
            {
                _endsAtLocalUtc = null;
            }
        }
    }
}
