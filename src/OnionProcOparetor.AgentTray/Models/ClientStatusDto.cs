namespace OnionProcOparetor.AgentTray.Models;

/// <summary>ผลลัพธ์จาก GET http://localhost:8788/status ของ Agent Service</summary>
public class ClientStatusDto
{
    public string MachineName { get; set; } = string.Empty;
    public string ClientGuid { get; set; } = string.Empty;
    public bool IsEnabled { get; set; }
    public int RulesCount { get; set; }
    public DateTime? LastPollAt { get; set; }
    public bool LastPollSucceeded { get; set; }
    public bool Bypassed { get; set; }
    public bool UsingFallback { get; set; }

    /// <summary>true = เครื่องอยู่ในรอบสอบ (M1-2, 2026-11-11) - ใช้ตอน AgentTray เพิ่งเริ่มทำงาน (เช่น Tray ถูกกู้ขึ้นมาใหม่
    /// กลางรอบสอบ) ให้เปิด Exam Shell ได้ทันที ก่อนจะมี push "ExamStatus" ครั้งถัดไป</summary>
    public bool ExamActive { get; set; }

    public int? ExamRoundId { get; set; }

    // ---- Sign-in (WP3-3, 2026-10-31) - เหตุผลเดียวกับ ExamActive ด้านบน (pull ตอนเริ่ม
    // ทำงาน ก่อนจะมี push "SignInStatus" ครั้งถัดไปมาอัปเดต) ----
    public bool RequireLogin { get; set; }

    /// <summary>false = โมดูลสอนปิด (M0-4, 2026-11-10) - ซ่อนปุ่มยกมือ ค่าเริ่มต้น true เผื่อ Agent เก่าที่ไม่ส่ง field นี้</summary>
    public bool TeachingEnabled { get; set; } = true;
    public string? LoginScreenMessage { get; set; }
    public string? LockScreenDefaultMessage { get; set; }
    public int AutoLogoutIdleMinutes { get; set; } = 15;
    public string? CurrentStudentCode { get; set; }
    public string? CurrentStudentName { get; set; }

    /// <summary>true = เครื่องนี้ตั้งค่า secret รหัสฉุกเฉินไว้แล้ว (WP3-4b, 2026-10-31) - StudentLoginWindow ใช้เปิด/ปิดลิงก์ "รหัสฉุกเฉิน"</summary>
    public bool EmergencyCodeConfigured { get; set; }

    /// <summary>true = เครื่องนี้มีรายการค้างอยู่ในคิวยกมือตอนนี้ (WP4-2, 2026-11-01 - แก้ตาม feedback ก่อน
    /// merge) RaiseHandBadgeWindow poll ค่านี้ทุก ~5 วิ (เหมือน StudentLoginWindow poll emergencyCodeConfigured)
    /// แล้วปิดตัวเองเมื่อกลายเป็น false</summary>
    public bool RaisedHand { get; set; }

    /// <summary>ตำแหน่งในคิวปัจจุบัน (1 = คิวแรก) - มีค่าเฉพาะตอน RaisedHand เป็น true</summary>
    public int? RaiseHandQueuePosition { get; set; }
}
