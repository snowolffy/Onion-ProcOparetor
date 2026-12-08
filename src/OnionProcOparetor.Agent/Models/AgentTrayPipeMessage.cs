namespace OnionProcOparetor.Agent.Models;

/// <summary>
/// Envelope กลางของทุก message ที่ Agent ส่งผ่าน named pipe ไปหา AgentTray (ดู AgentTrayNotifier)
/// Type บอกว่า AgentTray ควรทำอะไร:
/// - "Broadcast" — โชว์ popup ข้อความ (ใช้ Message/Title)
/// - "ShowLockScreen" — แสดงหน้าจอล็อกเต็มจอ (Message/Title ไม่ใช้)
/// - "HideLockScreen" — ปิดหน้าจอล็อก (Message/Title ไม่ใช้)
/// - "StartVncSession" — สั่งให้ AgentTray start winvnc.exe เอง (ใช้ RequestingConsoleSessionId) - ต้อง
///   ทำจาก AgentTray (รันใน user session จริง) ไม่ใช่ Agent (Session 0) เพราะ Session 0 isolation ทำให้
///   process ใน Session 0 capture หน้าจอของ user session ไม่ได้เลย (verify แล้วจริงจากการ debug -
///   winvnc.exe ที่ Agent spawn เอง connect+auth ผ่านหมดแต่ตอบ ServerInit ไม่ได้เพราะไม่เห็น desktop)
/// - "StopVncSession" — สั่งให้ AgentTray หยุด winvnc.exe (Message/Title/RequestingConsoleSessionId
///   ไม่ใช้) - Agent ส่งเองอัตโนมัติตอน VncSessionManager.MonitorSessionAsync เห็นว่าไม่มี Console
///   ต่อเข้ามาเลย/reconnect ไม่ทันเวลา (lazy-start ตั้งแต่ Step 4a ต้องไม่ถือ resource ค้าง)
/// - "BlockTargetInput" — สั่งให้ AgentTray บล็อก physical keyboard/mouse ของนักเรียนชั่วคราว (Message/
///   Title/RequestingConsoleSessionId ไม่ใช้) ระหว่างครูควบคุมเครื่องผ่าน full-screen VNC (ดู
///   PhysicalInputBlocker ฝั่ง AgentTray) - ต้องทำจาก AgentTray เพราะเหตุผลเดียวกับ StartVncSession
///   (Session 0 isolation กันไม่ให้ Agent ติดตั้ง low-level hook ที่เห็น input ของ user session ได้)
/// - "UnblockTargetInput" — สั่งให้ AgentTray คืนสิทธิ์ physical input ให้นักเรียน (Message/Title/
///   RequestingConsoleSessionId ไม่ใช้)
/// - "ShowShutdownNotify" — โชว์หน้าต่างนับถอยหลังมุมจอก่อน shutdown/restart
///   (ใช้ Action = "Shutdown"|"Restart" และ DelaySeconds)
/// - "GetRunningProcesses" — สั่งให้ AgentTray สแกนโปรแกรมที่มีหน้าต่างอยู่บน desktop จริง แล้วส่งผล
///   กลับผ่าน local HTTP callback (ใช้ RequestingConsoleSessionId) - ต้องทำจาก AgentTray (รันใน user
///   session จริง) ไม่ใช่ Agent (Session 0) เพราะเหตุผลเดียวกับ StartVncSession
/// - "ExamStatus" (M1-2, 2026-11-11) — แจ้งว่าเครื่องอยู่ในรอบสอบ (ExamActive = true, ExamRoundId) หรือออกแล้ว
///   (false) AgentTray เปิด/เปิดใหม่/ปิด Exam Shell ตามนี้ ส่งเฉพาะตอนสถานะเปลี่ยน (แทน "ExamModeStatus" เดิมของ WP2-2)
/// - "ShowLockScreen" (แก้ WP3-3, 2026-10-31) — ใช้ Message ด้วยแล้ว: ข้อความที่ตัดสินแล้ว (payload จาก
///   Console ถ้ามี ไม่งั้น SignInSettings.LockScreenDefaultMessage จาก Server) null/ว่าง = ให้ AgentTray
///   ใช้ค่า const ของตัวเอง (LockScreenWindow.LockMessage) เป็น fail-safe สุดท้าย
/// - "StudentLogout" (P2-T1) — Server ปิด session นักเรียนของเครื่องนี้แล้ว (ครู force-logout) ให้ AgentTray ล้างสถานะ
///   นักเรียนแล้วกลับจอ sign-in (ไม่ใช้ field อื่น)
/// - "SignInStatus" (WP3-3, 2026-10-31) — แจ้งสถานะ "ต้องล็อกอินไหม" ให้ขึ้น/ลบจอล็อกอินนักเรียน (ใช้
///   RequireLogin + Message = ข้อความบนจอล็อกอิน) ส่งเฉพาะตอน "เปลี่ยนสถานะจริง" เหมือน ExamModeStatus
/// - "CollectFile" (WP4-3, 2026-11-01) — สั่งให้ AgentTray โชว่ตัวเลือกไฟล์ให้นักเรียนเลือกส่ง (ใช้
///   CollectFileJobId/CollectFileJobName/CollectFileNamePattern/CollectFileClosesAtUtc/CollectFileMaxSizeMb -
///   ทุกตัวมาจาก Server สดๆ ผ่าน GetCollectionJobForAgentAsync ไม่ใช่ค่าที่ติดมากับ command payload เดิม)
/// - "StartScreenView" (WP4-4, 2026-11-01) — เปิดหน้าต่างดูจอครู (ใช้ ViewerMode: "FullscreenLocked"|
///   "Windowed", TeacherDisplayName) - ส่งครั้งเดียวตอนเริ่ม ไม่ใช้ Message/Title
/// - "StopScreenView" — ปิดหน้าต่างดูจอครู (ไม่ใช้ field อื่น)
/// - "ScreenFrame" — เฟรมจอครูเฟรมถัดไป (ใช้ FrameBase64) - ส่งถี่ 5-10 ครั้ง/วิ ระหว่างกำลังส่งจอ ต่าง
///   จาก message ชนิดอื่นที่ส่งน้อยและเรียกเป็นครั้งๆ (ดู AgentTrayNotifier.SendScreenFrameAsync เรื่อง
///   ทำไมเลือก reconnect ต่อเฟรมแทนเปิด connection ค้างยาว)
///
/// สำคัญ: ไฟล์นี้ถูก "ก๊อปมือ" ไว้ 2 ที่ (Agent/Models + AgentTray/Models) เพราะ solution นี้
/// ไม่มี shared class library ระหว่างโปรเจกต์เลย (ดู LogEntryDto ที่ก๊อปแบบเดียวกัน) -
/// แก้ field ตรงนี้เมื่อไหร่ต้องแก้อีกฝั่งให้ตรงกันเสมอ ไม่งั้น JSON deserialize แล้ว field หาย
///
/// WP2b (2026-10-30): เพิ่ม Secret - AgentTrayNotifier แนบ LoopbackSecret.Value ของ Agent ตัวนี้มาด้วย
/// "ทุก" message ไม่ว่า Type ไหน (ดู AgentTrayNotifier.SendAsync) ฝั่ง AgentTray (BroadcastPipeListener)
/// เก็บค่านี้ไว้ล่าสุดเสมอ (LoopbackSecretStore) แล้วแนบกลับไปกับ /vnc/session-result และ
/// /processes/list-result เพื่อปิดช่องที่ process อื่นบนเครื่องเดียวกันยิง PID/ผลปลอมเข้ามาที่ loopback
/// endpoint 2 ตัวนี้ได้โดยไม่ต้องผ่าน AgentTray จริง (Agent เป็นฝั่งเดียวที่รู้ค่าจริงและตรวจเอง - ดู
/// LoopbackSecret.Matches) เพราะแนบมาทุก message จึงทำให้ secret sync กันเสมอแม้ Agent restart แล้วสุ่ม
/// ค่าใหม่ - ค่าใหม่มาถึง AgentTray ในคำสั่ง StartVncSession/GetRunningProcesses เดียวกันกับที่ทำให้ต้อง
/// callback กลับมาอยู่แล้ว ไม่ต้องมี round-trip แยก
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

    /// <summary>WP2b: secret ปัจจุบันของ Agent process นี้ (ดู LoopbackSecret) แนบมาทุก message - ไม่ใช้ต่อ Type ใดโดยเฉพาะ</summary>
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

    /// <summary>ใช้เฉพาะ Type = "StartScreenView" (WP4-4, 2026-11-01) - "FullscreenLocked" หรือ "Windowed" (ดู ScreenBroadcastViewerMode)</summary>
    public string? ViewerMode { get; set; }

    /// <summary>ใช้เฉพาะ Type = "StartScreenView" - ชื่อที่แสดงของครูที่กำลังส่งจอ</summary>
    public string? TeacherDisplayName { get; set; }

    /// <summary>ใช้เฉพาะ Type = "ScreenFrame" - เฟรม JPEG เข้ารหัส Base64 เฟรมถัดไป</summary>
    public string? FrameBase64 { get; set; }
}
