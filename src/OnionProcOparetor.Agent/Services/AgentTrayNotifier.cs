using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using OnionProcOparetor.Agent.Models;

namespace OnionProcOparetor.Agent.Services;

/// <summary>
/// สั่ง OnionProcOparetor.AgentTray (WPF tray app ที่รันอยู่ใน interactive user session) ให้ทำ
/// อะไรบางอย่างที่ต้องมี desktop ของ user จริง - จำเป็นเพราะ Agent เป็น Windows Service รันใน
/// Session 0 ซึ่งมองไม่เห็น desktop ของ user เลย (MessageBox.Show หรือ LockWorkStation() ที่เรียก
/// ตรงจาก Service จะไม่มีผลกับ user session เลย)
///
/// สื่อสารผ่าน named pipe (Agent = client, AgentTray = server) - mechanism เดิมที่มีอยู่แล้ว
/// (ClientApiClient ฝั่ง Tray คุยกับ Agent ผ่าน local HTTP :8788) เป็นแบบ on-demand เท่านั้น
/// (Tray ดึงข้อมูลเองตอน user เปิดหน้า Status/กด Refresh - ไม่มี background listener ใดๆ)
/// ใช้ push แบบนี้ไม่ได้ เลยต้องมี channel ใหม่ที่ Tray ฟังอยู่ตลอดเวลา
///
/// Protocol: ส่ง JSON บรรทัดเดียวเป็น envelope { Type, Message?, Title? } - Type บอกว่า
/// AgentTray ควรทำอะไร (ดู AgentTrayPipeMessage) ออกแบบให้ขยาย Type ใหม่ๆ ต่อได้ง่าย
///
/// fail-secure: ถ้าส่งไม่สำเร็จจะไม่ throw ออกไปเด็ดขาด - command ยัง ack กลับ server ตามปกติ
///
/// มี safety net ในตัว: ถ้าส่งไม่สำเร็จครั้งแรก จะพยายามสตาร์ท AgentTray ขึ้นมาใหม่ใน user
/// session ที่ active อยู่ (ดู AgentTrayRecoveryService) แล้วลองส่งซ้ำ "อีกครั้งเดียว" -
/// ครอบคลุมทั้งเคสที่ Tray ถูก kill ทิ้งกลางคัน และเคสที่ไม่เคยมี Tray รันอยู่เลยตั้งแต่แรก
/// </summary>
public class AgentTrayNotifier
{
    /// <summary>ต้องตรงกับ BroadcastPipeListener.PipeName ฝั่ง AgentTray เป๊ะๆ</summary>
    public const string PipeName = "OnionProcOparetor.AgentTray.Broadcast";

    private readonly ILogger<AgentTrayNotifier> _logger;
    private readonly AgentTrayRecoveryService _recoveryService;
    private readonly LoopbackSecret _loopbackSecret;

    public AgentTrayNotifier(ILogger<AgentTrayNotifier> logger, AgentTrayRecoveryService recoveryService, LoopbackSecret loopbackSecret)
    {
        _logger = logger;
        _recoveryService = recoveryService;
        _loopbackSecret = loopbackSecret;
    }

    public Task<bool> SendBroadcastMessageAsync(BroadcastMessagePayload payload, CancellationToken ct)
    {
        var envelope = new AgentTrayPipeMessage
        {
            Type = "Broadcast",
            Message = payload.Message,
            Title = payload.Title
        };

        return SendAsync(envelope, $"BroadcastMessage (title: {payload.Title})", ct);
    }

    /// <summary>
    /// สั่งให้ AgentTray แสดงหน้าจอล็อกเต็มจอ (LockScreenWindow) - ต้องส่งผ่าน AgentTray เสมอ เพราะ
    /// Session 0 (Agent) ไม่มี desktop ให้แสดง window ได้เลย
    ///
    /// resolvedMessage (WP3-3, 2026-10-31) - CommandProcessor.HandleShowLockScreenAsync เป็นคนตัดสิน
    /// ข้อความสุดท้ายแล้วก่อนเรียกมาที่นี่ (payload.message จาก Console ถ้าครูพิมพ์มา ไม่งั้น fallback
    /// ไป ClientState.LockScreenDefaultMessage จาก Server) ที่นี่แค่ส่งต่อ - ไม่ตัดสินใจอะไรเอง
    /// </summary>
    public Task<bool> SendShowLockScreenAsync(string? resolvedMessage, string? lockedBy, CancellationToken ct)
    {
        var envelope = new AgentTrayPipeMessage { Type = "ShowLockScreen", Message = resolvedMessage, LockedBy = lockedBy };
        return SendAsync(envelope, $"ShowLockScreen (message: {resolvedMessage}, lockedBy: {lockedBy})", ct);
    }

    /// <summary>สั่งให้ AgentTray ปิดหน้าจอล็อก - ทางเดียวที่ปลดล็อกเครื่องได้ตามดีไซน์ (ครูกดจาก Console เท่านั้น)</summary>
    public Task<bool> SendHideLockScreenAsync(CancellationToken ct)
    {
        var envelope = new AgentTrayPipeMessage { Type = "HideLockScreen" };
        return SendAsync(envelope, "HideLockScreen", ct);
    }

    /// <summary>
    /// สั่งให้ AgentTray start winvnc.exe เอง (ต้องทำจาก AgentTray เท่านั้น - รันใน user session จริง
    /// ต่างจาก Agent เอง (Session 0) ที่ capture หน้าจอไม่ได้เลย - ดู comment ยาวใน AgentTrayPipeMessage)
    /// คืนค่า bool บอกว่า "ส่งคำสั่งถึง AgentTray สำเร็จไหม" เท่านั้น (ไม่ใช่ว่า VNC session เปิดสำเร็จไหม -
    /// อันนั้นมาทาง local HTTP callback /vnc/session-result แยกต่างหาก เพราะ start จริงใช้เวลา) ถ้าคืน
    /// false (เช่นไม่มี user login อยู่หน้าเครื่อง) ผู้เรียกต้องแจ้ง Console ว่าล้มเหลวทันที ไม่ต้องรอ callback
    /// </summary>
    public Task<bool> SendStartVncSessionAsync(string requestingConsoleSessionId, CancellationToken ct)
    {
        var envelope = new AgentTrayPipeMessage { Type = "StartVncSession", RequestingConsoleSessionId = requestingConsoleSessionId };
        return SendAsync(envelope, "StartVncSession", ct);
    }

    /// <summary>
    /// สั่งให้ AgentTray สแกนโปรแกรมที่มีหน้าต่างอยู่บน desktop จริง - ต้องทำจาก AgentTray เท่านั้น
    /// (รันใน user session จริง) เพราะ Session 0 ของ Agent มองไม่เห็นหน้าต่างของ user session เลย
    /// เหตุผลเดียวกับ SendStartVncSessionAsync คืนค่า bool บอกว่า "ส่งคำสั่งถึง AgentTray สำเร็จไหม"
    /// เท่านั้น ผลจริง (list ของ process) มาทาง local HTTP callback /processes/list-result แยกต่างหาก
    /// </summary>
    public Task<bool> SendGetRunningProcessesAsync(string requestingConsoleSessionId, CancellationToken ct)
    {
        var envelope = new AgentTrayPipeMessage { Type = "GetRunningProcesses", RequestingConsoleSessionId = requestingConsoleSessionId };
        return SendAsync(envelope, "GetRunningProcesses", ct);
    }

    /// <summary>สั่งให้ AgentTray หยุด winvnc.exe - เรียกจาก VncSessionManager.MonitorSessionAsync ตอนไม่มี Console ต่อเข้ามาเลย (lazy-start ต้องไม่ถือ resource ค้างถ้าไม่มีใครใช้)</summary>
    public Task<bool> SendStopVncSessionAsync(CancellationToken ct)
    {
        var envelope = new AgentTrayPipeMessage { Type = "StopVncSession" };
        return SendAsync(envelope, "StopVncSession", ct);
    }

    /// <summary>
    /// สั่งให้ AgentTray บล็อก physical keyboard/mouse ของนักเรียนชั่วคราว (Toggle Target Input) - ต้อง
    /// ส่งผ่าน AgentTray เสมอ เพราะ Session 0 (Agent) ไม่มีสิทธิ์ install low-level hook ที่เห็น input
    /// ของ user session ได้เลย (ดู PhysicalInputBlocker ฝั่ง AgentTray)
    /// </summary>
    public Task<bool> SendBlockTargetInputAsync(CancellationToken ct)
    {
        var envelope = new AgentTrayPipeMessage { Type = "BlockTargetInput" };
        return SendAsync(envelope, "BlockTargetInput", ct);
    }

    /// <summary>สั่งให้ AgentTray คืนสิทธิ์ physical input ให้นักเรียน</summary>
    public Task<bool> SendUnblockTargetInputAsync(CancellationToken ct)
    {
        var envelope = new AgentTrayPipeMessage { Type = "UnblockTargetInput" };
        return SendAsync(envelope, "UnblockTargetInput", ct);
    }

    /// <summary>
    /// สั่งให้ AgentTray แสดงหน้าต่างนับถอยหลังมุมจอก่อน shutdown/restart (ShutdownNotifyWindow)
    /// แทน Broadcast popup ธรรมดาที่ใช้อยู่เดิม - popup เดิมโชว์ข้อความครั้งเดียวแล้วเงียบไปเลย
    /// จนเครื่องดับ (user ไม่รู้ว่าเหลือเวลาเท่าไหร่จริงๆ) อันใหม่นับถอยหลังให้เห็นตลอด
    ///
    /// สำคัญเรื่อง drift: caller ต้อง await method นี้ให้เสร็จ "ก่อน" เริ่มจับเวลาจริงฝั่ง Agent
    /// (ดู CommandProcessor.HandlePowerActionAsync) เพื่อไม่ให้เวลาที่ใช้ต่อ pipe + ส่ง JSON
    /// (ปกติไม่กี่ ms แต่ถ้า Tray ไม่ได้รันอยู่จะ timeout ถึง 3 วิ) ถูกนับรวมไปในเวลาที่ user เห็น
    /// คืนค่า bool เหมือน method อื่นๆ (ส่งถึง Tray สำเร็จไหม) ให้ผู้เรียกใช้ตัดสินใจ retry ได้ (ดู Part 4)
    /// </summary>
    public Task<bool> SendShutdownNotifyAsync(bool isRestart, int delaySeconds, CancellationToken ct)
    {
        var action = isRestart ? "Restart" : "Shutdown";
        var envelope = new AgentTrayPipeMessage
        {
            Type = "ShowShutdownNotify",
            Action = action,
            DelaySeconds = delaySeconds
        };

        return SendAsync(envelope, $"ShowShutdownNotify ({action}, {delaySeconds} วิ)", ct);
    }

    /// <summary>
    /// แจ้ง AgentTray ว่าเครื่องนี้อยู่ในรอบสอบ (ล็อกเครื่อง) หรือออกแล้ว (M1-2) - Tray เปิด/ปิด Exam Shell ตามนี้
    /// ส่งเฉพาะตอนสถานะเปลี่ยน (ดู Worker.ScanRunningProcessesAsync)
    /// </summary>
    public Task<bool> SendExamStatusAsync(bool active, int? roundId, CancellationToken ct)
    {
        var envelope = new AgentTrayPipeMessage { Type = "ExamStatus", ExamActive = active, ExamRoundId = roundId };
        return SendAsync(envelope, $"ExamStatus (active: {active}, round: {roundId})", ct);
    }

    /// <summary>
    /// สั่งให้ AgentTray ขึ้น/ลบจอล็อกอินนักเรียน (StudentLoginWindow) ตามสถานะ "ต้องล็อกอินไหม" (WP3-3,
    /// 2026-10-31) - ผู้เรียก (Worker.ScanRunningProcessesAsync) ส่งเฉพาะตอน "สถานะเปลี่ยนจริง" เท่านั้น
    /// (เหตุผลเดียวกับ SendExamStatusAsync) requireLogin=false ไม่ได้แปลว่า "ปิดจอล็อกอินทันที" เสมอ
    /// ไป - ถ้ามีนักเรียน login ใช้เครื่องอยู่แล้วตอนนั้น AgentTray เป็นคนตัดสินเองว่าไม่ต้องทำอะไร (ดู
    /// App.xaml.cs OnSignInStatusChanged)
    /// </summary>
    public Task<bool> SendSignInStatusAsync(bool requireLogin, string? loginScreenMessage, bool teachingEnabled, CancellationToken ct)
    {
        var envelope = new AgentTrayPipeMessage { Type = "SignInStatus", RequireLogin = requireLogin, Message = loginScreenMessage, TeachingEnabled = teachingEnabled };
        return SendAsync(envelope, $"SignInStatus (requireLogin: {requireLogin}, teachingEnabled: {teachingEnabled})", ct);
    }

    /// <summary>สั่งให้ AgentTray ล้างสถานะนักเรียนที่ login ค้างแล้วกลับจอ sign-in (P2-T1 - ครู force-logout จาก Console)</summary>
    public Task<bool> SendStudentLogoutAsync(CancellationToken ct) =>
        SendAsync(new AgentTrayPipeMessage { Type = "StudentLogout" }, "StudentLogout (server ended session)", ct);

    /// <summary>
    /// สั่งให้ AgentTray โชว่ตัวเลือกไฟล์ให้นักเรียนเลือกส่ง (WP4-3, 2026-11-01) - รายละเอียดทั้งหมด
    /// (jobName/fileNamePattern/closesAtUtc/maxFileSizeMb) เป็นค่าที่ CommandProcessor.HandleCollectFileAsync
    /// ไปขอจาก Server มาสดๆ แล้ว (GetCollectionJobForAgentAsync) ไม่ใช่ค่าที่ติดมากับ command payload เดิม
    /// คืนค่า bool บอกว่า "ส่งคำขอถึง AgentTray สำเร็จไหม" เท่านั้น - ผลจริง (ส่งไฟล์สำเร็จ/ไม่สำเร็จ) เป็น
    /// เรื่องของ AgentTray คุยกับ user เอง ไม่มี callback กลับมาที่ CommandProcessor (ต่างจาก VNC/ProcessList
    /// เพราะ "ส่งคำขอถึง Tray แล้ว" คือจุดจบของ command นี้จริงๆ - การอัปโหลดไฟล์จริงเป็น flow คนละอันที่
    /// ทำผ่าน local HTTP /files/collect-result แยกไปเลย ไม่ผ่าน command/ack pipeline นี้)
    /// </summary>
    public Task<bool> SendCollectFileRequestAsync(int jobId, string jobName, string? fileNamePattern, DateTime? closesAtUtc, int maxFileSizeMb, CancellationToken ct)
    {
        var envelope = new AgentTrayPipeMessage
        {
            Type = "CollectFile",
            CollectFileJobId = jobId,
            CollectFileJobName = jobName,
            CollectFileNamePattern = fileNamePattern,
            CollectFileClosesAtUtc = closesAtUtc,
            CollectFileMaxSizeMb = maxFileSizeMb
        };

        return SendAsync(envelope, $"CollectFile (job {jobId}: '{jobName}')", ct);
    }

    /// <summary>
    /// สั่งให้ AgentTray เปิดหน้าต่างดูจอครู (WP4-4, 2026-11-01) - ต้องส่งผ่าน AgentTray เสมอ (Agent
    /// เอง Session 0 ไม่มี desktop ให้แสดง window ได้เลย - เหตุผลเดียวกับ ShowLockScreen)
    /// </summary>
    public Task<bool> SendStartScreenViewAsync(string viewerMode, string? teacherDisplayName, CancellationToken ct)
    {
        var envelope = new AgentTrayPipeMessage
        {
            Type = "StartScreenView",
            ViewerMode = viewerMode,
            TeacherDisplayName = teacherDisplayName
        };

        return SendAsync(envelope, $"StartScreenView (viewerMode: {viewerMode})", ct);
    }

    /// <summary>สั่งให้ AgentTray ปิดหน้าต่างดูจอครู - ครูกด "หยุดส่ง" หรือ Agent หลุด SignalR กลางทาง</summary>
    public Task<bool> SendStopScreenViewAsync(CancellationToken ct)
    {
        var envelope = new AgentTrayPipeMessage { Type = "StopScreenView" };
        return SendAsync(envelope, "StopScreenView", ct);
    }

    /// <summary>
    /// ส่งเฟรมจอครูเฟรมถัดไปให้ AgentTray (WP4-4, 2026-11-01) - "ไม่" ใช้ SendAsync/auto-recover ปกติ
    /// โดยตั้งใจ: เฟรมมาถี่ 5-10 ครั้ง/วิ ถ้าเฟรมหนึ่งส่งไม่ถึง (เช่น AgentTray เพิ่งถูก kill ไปพอดี)
    /// การไปพยายาม auto-recover (สตาร์ท AgentTray ใหม่ + รอ 2.5 วิ) จะไปหน่วงเฟรมถัดไปทั้งคิวรวมกันนาน
    /// เกินไป - ปล่อยเฟรมนั้นข้ามไปเฉยๆ (ครูเห็น "X/Y เครื่องรับได้" น้อยลงชั่วคราวเท่านั้น) เฟรมถัดไป
    /// (อีกไม่ถึง 200ms) จะลองใหม่เองตามปกติ ไม่มีผลเสียสะสม เพราะไม่มี state อะไรต้องรักษาข้ามเฟรม
    ///
    /// ส่งเป็น message เดี่ยว (reconnect pipe ใหม่ทุกเฟรม) เหมือน message ชนิดอื่นในคลาสนี้ทั้งหมด ไม่ใช้
    /// connection ค้างยาว - เหตุผล: ก) ง่ายกว่ามาก ไม่ต้องจัดการ connection lifecycle แยกจากที่มีอยู่แล้ว
    /// ข) วัดจริงแล้ว (ดู WP4-4 test harness) connect+ส่ง 1 เฟรมบน local named pipe ใช้เวลาต่ำกว่า 5ms
    /// ซึ่งเหลือเฟือสำหรับ 8 fps (ต้องการแค่ &lt;125ms/เฟรม) ค) ขนาดเฟรมที่เลือก (JPEG คุณภาพต่ำ ย่อ
    /// ความละเอียด) อยู่ในหลักสิบ KB - ไม่มี hard limit ของ NamedPipeServerStream/StreamReader.ReadLineAsync
    /// ที่จะชนในขนาดนี้ (ปัญหาจริงของ pipe นี้คือ "ค้างถ้าไม่มีคนอ่าน" ไม่ใช่ "message ใหญ่เกินไป" - ดู
    /// BroadcastPipeListener.ReadTimeout - ซึ่ง timeout 10 วิเหลือเฟือสำหรับเฟรมขนาดนี้)
    /// </summary>
    public async Task<bool> SendScreenFrameAsync(byte[] jpegBytes, CancellationToken ct)
    {
        var envelope = new AgentTrayPipeMessage
        {
            Type = "ScreenFrame",
            FrameBase64 = Convert.ToBase64String(jpegBytes),
            Secret = _loopbackSecret.Value
        };

        try
        {
            await SendOnceAsync(envelope, ct);
            return true;
        }
        catch (Exception ex)
        {
            // debug เท่านั้น (ไม่ใช่ warning) - ตั้งใจ: ข้ามเฟรมเดี่ยวๆ เป็นเรื่องปกติที่ยอมรับได้ตาม
            // doc comment ด้านบน ไม่ใช่ความผิดพลาดที่ต้องสนใจทุกครั้ง (จะรัว log ที่ 5-10 ครั้ง/วิ)
            _logger.LogDebug(ex, "ส่งเฟรมจอครูให้ AgentTray ไม่สำเร็จ (ข้ามเฟรมนี้ไป - เฟรมถัดไปจะลองใหม่เอง)");
            return false;
        }
    }

    /// <summary>
    /// คืน true ถ้าส่งถึง AgentTray สำเร็จจริง, false ถ้าไม่สำเร็จ (ยังคง fail-secure เหมือนเดิม -
    /// ไม่ throw ออกไป เพื่อไม่ให้ command processing ทั้งสายพัง) ผู้เรียกใช้ค่านี้ไปรายงาน
    /// "ผลจริง" กลับ Server ได้ (ดู CommandProcessor) - เดิม method นี้คืน void เลยไม่มีใคร
    /// รู้เลยว่า action ที่สั่งไปทำได้จริงหรือเปล่า
    /// </summary>
    private async Task<bool> SendAsync(AgentTrayPipeMessage envelope, string logContext, CancellationToken ct)
    {
        // WP2b: แนบ secret ปัจจุบันไปกับ "ทุก" message ไม่ว่า Type ไหน - จุดเดียวที่ต้องแก้เพื่อให้ทุก
        // caller ข้างบน (SendBroadcastMessageAsync, SendStartVncSessionAsync ฯลฯ) ได้ secret ไปด้วยโดย
        // ไม่ต้องแก้ทีละที่ ทำให้ AgentTray ได้ secret ตัวล่าสุดเสมอแม้ Agent restart แล้วสุ่มค่าใหม่ (ค่าใหม่
        // มาถึงพร้อมคำสั่ง StartVncSession/GetRunningProcesses ที่ทำให้ต้อง callback กลับมาอยู่แล้ว)
        envelope.Secret = _loopbackSecret.Value;

        try
        {
            await SendOnceAsync(envelope, ct);
            _logger.LogInformation("ส่ง {LogContext} ให้ AgentTray สำเร็จ", logContext);
            return true;
        }
        catch (Exception firstAttemptError)
        {
            _logger.LogWarning(firstAttemptError,
                "ส่ง {LogContext} ให้ AgentTray ไม่สำเร็จในครั้งแรก - จะลอง auto-recover (สตาร์ท AgentTray ใหม่) แล้วส่งซ้ำอีกครั้งเดียว",
                logContext);

            return await TryRecoverThenRetryAsync(envelope, logContext, ct);
        }
    }

    /// <summary>
    /// safety net: สตาร์ท AgentTray ใหม่ใน user session แล้วลองส่งซ้ำ "ครั้งเดียว"
    /// ถ้ายังไม่สำเร็จอีก log error แล้วปล่อยผ่าน (คืน false) - ไม่ throw ตามหลัก fail-secure เดิม
    ///
    /// จำกัดที่ retry ครั้งเดียวโดยตั้งใจ: ทั้ง flow นี้ถูกเรียกจาก CommandProcessor ซึ่งมี
    /// command อื่นรอคิวอยู่ ยิ่ง retry มากยิ่งหน่วงทั้งสาย - ถ้าสตาร์ทใหม่แล้วยังส่งไม่ได้
    /// แปลว่าปัญหาไม่ใช่แค่ "Tray ไม่ได้รันอยู่" การลองซ้ำอีกก็ไม่ช่วยอะไร
    ///
    /// เวลารวมสูงสุดต่อ 1 command ที่ Tray ตายอยู่: 3 วิ (connect ครั้งแรก timeout)
    /// + ~0.2 วิ (สตาร์ท process) + 2.5 วิ (รอ Tray เปิด pipe) + 3 วิ (connect ครั้งที่ 2 timeout)
    /// ≈ 8.7 วิ ในกรณีแย่ที่สุด - และเฉพาะตอนที่ recover ไม่ติด cooldown เท่านั้น
    /// ถ้าติด cooldown จะเหลือแค่ 3 วิเท่าพฤติกรรมเดิม
    /// </summary>
    private async Task<bool> TryRecoverThenRetryAsync(AgentTrayPipeMessage envelope, string logContext, CancellationToken ct)
    {
        bool recovered;
        try
        {
            recovered = await _recoveryService.TryRecoverAsync(ct);
        }
        catch (Exception recoveryError)
        {
            _logger.LogError(recoveryError, "AgentTray auto-recover ล้มเหลวด้วย exception ที่ไม่คาดคิด - ข้าม {LogContext} ไป", logContext);
            return false;
        }

        if (!recovered)
        {
            _logger.LogError(
                "ส่ง {LogContext} ให้ AgentTray ไม่สำเร็จ และ auto-recover ก็ไม่สำเร็จ - ข้ามไป (fail-secure: command ยัง ack กลับ server ตามปกติ)",
                logContext);
            return false;
        }

        try
        {
            await SendOnceAsync(envelope, ct);
            _logger.LogInformation(
                "AgentTray auto-recover สำเร็จ: ส่ง {LogContext} ได้แล้วหลังสตาร์ท AgentTray ใหม่", logContext);
            return true;
        }
        catch (Exception retryError)
        {
            _logger.LogError(retryError,
                "AgentTray auto-recover: สตาร์ท AgentTray ใหม่สำเร็จแล้วแต่ยังส่ง {LogContext} ไม่ได้อยู่ดี - ข้ามไป (ไม่ retry ต่อ)",
                logContext);
            return false;
        }
    }

    /// <summary>ส่งจริงครั้งเดียว - throw ถ้าไม่สำเร็จ (ผู้เรียกเป็นคนจัดการ)</summary>
    private static async Task SendOnceAsync(AgentTrayPipeMessage envelope, CancellationToken ct)
    {
        using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.Asynchronous);

        // timeout สั้นๆ พอ - ถ้า Tray ไม่ได้รันอยู่ (ไม่มี user login) ต้อง fail เร็ว ไม่ค้าง command processing
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(ConnectTimeout);
        await client.ConnectAsync(timeoutCts.Token);

        var json = JsonSerializer.Serialize(envelope);
        var bytes = Encoding.UTF8.GetBytes(json + "\n");
        await client.WriteAsync(bytes, ct);
        await client.FlushAsync(ct);
    }

    /// <summary>เวลารอต่อ pipe สูงสุดต่อ 1 ครั้ง - สั้นพอที่จะไม่ค้าง command processing นาน</summary>
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(3);
}
