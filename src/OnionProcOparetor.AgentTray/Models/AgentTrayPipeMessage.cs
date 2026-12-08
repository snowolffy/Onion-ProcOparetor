namespace OnionProcOparetor.AgentTray.Models;

/// <summary>
/// Envelope กลางของทุก message ที่ได้รับจาก OnionProcOparetor.Agent ผ่าน named pipe
/// (ต้องตรงกับ AgentTrayPipeMessage ฝั่ง Agent เป๊ะๆ) Type บอกว่าควรทำอะไร:
/// - "Broadcast" — โชว์ popup ข้อความ (ใช้ Message/Title)
/// - "ShowLockScreen" — แสดงหน้าจอล็อกเต็มจอ (Message/Title ไม่ใช้)
/// - "HideLockScreen" — ปิดหน้าจอล็อก (Message/Title ไม่ใช้)
/// - "StartVncSession" — start winvnc.exe ในนี้เอง (ใช้ RequestingConsoleSessionId) - ต้องทำจาก
///   AgentTray เพราะรันใน user session จริง ต่างจาก Agent (Session 0 - capture หน้าจอไม่ได้เลย)
/// - "StopVncSession" — หยุด winvnc.exe (Message/Title/RequestingConsoleSessionId ไม่ใช้) - Agent
///   ส่งเองอัตโนมัติตอนไม่มี Console ต่อเข้ามาเลย/reconnect ไม่ทันเวลา (lazy-start)
/// - "ShowShutdownNotify" — โชว์หน้าต่างนับถอยหลังมุมจอก่อน shutdown/restart (ใช้ Action, DelaySeconds)
/// - "GetRunningProcesses" — สแกนโปรแกรมที่มีหน้าต่างอยู่บน desktop จริง แล้วส่งผลกลับผ่าน local HTTP
///   callback (ใช้ RequestingConsoleSessionId) - ต้องทำจาก AgentTray เพราะรันใน user session จริง
/// - "ExamStatus" (M1-2, 2026-11-11) — แจ้งว่าเครื่องอยู่ในรอบสอบ (ExamActive = true, ExamRoundId) หรือออกแล้ว
///   (false) AgentTray เปิด/เปิดใหม่/ปิด Exam Shell ตามนี้ ส่งเฉพาะตอนสถานะเปลี่ยน (แทน "ExamModeStatus" เดิมของ WP2-2)
/// - "ShowLockScreen" (แก้ WP3-3, 2026-10-31) — ใช้ Message ด้วยแล้ว: ข้อความที่ Agent ตัดสินแล้ว
///   (payload จาก Console หรือ fallback จาก SignInSettings.LockScreenDefaultMessage) null/ว่าง = ใช้
///   LockScreenWindow.LockMessage (const เดิม) เป็น fail-safe สุดท้าย
/// - "StudentLogout" (P2-T1) — Server ปิด session นักเรียนแล้ว (ครู force-logout) ล้างสถานะนักเรียนแล้วกลับจอ sign-in
/// - "SignInStatus" (WP3-3, 2026-10-31) — ขึ้น/ลบจอล็อกอินนักเรียน (StudentLoginWindow) (ใช้
///   RequireLogin + Message = ข้อความบนจอล็อกอิน) ดู App.xaml.cs OnSignInStatusChanged
/// - "CollectFile" (WP4-3, 2026-11-01) — โชว่ตัวเลือกไฟล์ให้นักเรียนเลือกส่ง (ใช้ CollectFileJobId/
///   CollectFileJobName/CollectFileNamePattern/CollectFileClosesAtUtc/CollectFileMaxSizeMb) ดู
///   CollectFileRequestWindow
/// - "StartScreenView" (WP4-4, 2026-11-01) — เปิดหน้าต่างดูจอครู (TeacherScreenViewWindow) (ใช้
///   ViewerMode: "FullscreenLocked"|"Windowed", TeacherDisplayName)
/// - "StopScreenView" — ปิดหน้าต่างดูจอครู (ไม่ใช้ field อื่น)
/// - "ScreenFrame" — เฟรมจอครูเฟรมถัดไป (ใช้ FrameBase64) - ส่งถี่ 5-10 ครั้ง/วิ
///
/// ต้อง "ตรงกัน" กับ OnionProcOparetor.Agent/Models/AgentTrayPipeMessage.cs เป๊ะๆ เสมอ เพราะ
/// solution นี้ไม่มี shared class library ระหว่างโปรเจกต์ (ก๊อปมือแบบเดียวกับ LogEntryDto) -
/// เพิ่ม/แก้ field ที่นี่แล้วต้องไปแก้อีกฝั่งด้วยทุกครั้ง
///
/// WP2b (2026-10-30): เพิ่ม Secret - ค่าปัจจุบันของ LoopbackSecret ฝั่ง Agent แนบมาทุก message
/// (ดู AgentTrayNotifier.SendAsync ฝั่ง Agent) BroadcastPipeListener เก็บค่านี้ไว้ใน
/// LoopbackSecretStore ทุกครั้งที่รับ message แล้ว ClientApiClient แนบกลับไปกับ
/// /vnc/session-result และ /processes/list-result เพื่อให้ Agent ตรวจได้ว่าเป็น AgentTray จริง
/// </summary>
public class AgentTrayPipeMessage
{
    public string Type { get; set; } = string.Empty;
    public string? Message { get; set; }
    public string? Title { get; set; }

    /// <summary>ใช้เฉพาะ Type = "ShowLockScreen" (P2-L2) - ชื่อที่แสดงของครูที่ล็อก · null = ไม่แสดง "ล็อกโดย"</summary>
    public string? LockedBy { get; set; }
    public string? RequestingConsoleSessionId { get; set; }

    /// <summary>ใช้เฉพาะ Type = "ShowShutdownNotify" - "Shutdown" หรือ "Restart"</summary>
    public string? Action { get; set; }

    /// <summary>ใช้เฉพาะ Type = "ShowShutdownNotify" - จำนวนวินาทีที่จะนับถอยหลังก่อนเครื่องดับจริง</summary>
    public int? DelaySeconds { get; set; }

    /// <summary>WP2b: secret ปัจจุบันของ Agent process (ดู LoopbackSecret ฝั่ง Agent) แนบมาทุก message - ไม่ใช้ต่อ Type ใดโดยเฉพาะ</summary>
    public string? Secret { get; set; }

    /// <summary>ใช้เฉพาะ Type = "ExamStatus" (M1-2) - true = เครื่องอยู่ในรอบสอบ ต้องมี Exam Shell</summary>
    public bool? ExamActive { get; set; }

    /// <summary>ใช้เฉพาะ Type = "ExamStatus" (M1-2) - รหัสรอบสอบ (ไว้ log)</summary>
    public int? ExamRoundId { get; set; }

    /// <summary>ใช้เฉพาะ Type = "SignInStatus" (WP3-3, 2026-10-31) - true = ต้อง login ก่อนใช้เครื่อง</summary>
    public bool? RequireLogin { get; set; }

    /// <summary>ใช้กับ Type = "SignInStatus" (M0-4, 2026-11-10) - false = โมดูลสอนปิด ให้ AgentTray ซ่อนปุ่มยกมือ (null/ไม่ส่ง = เปิด)</summary>
    public bool? TeachingEnabled { get; set; }

    // ---- ใช้เฉพาะ Type = "CollectFile" (WP4-3, 2026-11-01) ----
    public int? CollectFileJobId { get; set; }
    public string? CollectFileJobName { get; set; }
    public string? CollectFileNamePattern { get; set; }
    public DateTime? CollectFileClosesAtUtc { get; set; }
    public int? CollectFileMaxSizeMb { get; set; }

    /// <summary>ใช้เฉพาะ Type = "StartScreenView" (WP4-4, 2026-11-01) - "FullscreenLocked" หรือ "Windowed"</summary>
    public string? ViewerMode { get; set; }

    /// <summary>ใช้เฉพาะ Type = "StartScreenView" - ชื่อที่แสดงของครูที่กำลังส่งจอ</summary>
    public string? TeacherDisplayName { get; set; }

    /// <summary>ใช้เฉพาะ Type = "ScreenFrame" - เฟรม JPEG เข้ารหัส Base64 เฟรมถัดไป</summary>
    public string? FrameBase64 { get; set; }
}
