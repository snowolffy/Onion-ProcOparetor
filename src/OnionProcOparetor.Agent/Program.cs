using OnionProcOparetor.Agent;
using OnionProcOparetor.Agent.Models;
using OnionProcOparetor.Agent.Services;

// ---- Diagnostic เขียนไฟล์ตรงๆ ตั้งแต่บรรทัดแรกสุด (ก่อน WebApplication.CreateBuilder) ----
// จับค่า Environment.CurrentDirectory "ดิบ" ที่ Windows SCM ตั้งให้ตอน service เริ่ม
// (sc.exe create ไม่มีทาง set working directory ได้เลย - ปกติจะได้ %SystemRoot%\System32
// เสมอ ไม่ว่า .exe จะอยู่ที่ไหนก็ตาม) เพื่อยืนยัน/ปัดตกสมมติฐานเรื่อง working directory ผิด
StartupDiagnostics.WriteLine("==================================================");
StartupDiagnostics.WriteLine($"OnionProcOparetor.Agent starting - PID {Environment.ProcessId}");
// FileVersion (ไม่ใช่ AssemblyVersion ที่ตั้งใจคงที่ตาม Directory.Build.props เสมอ) - เปลี่ยนทุกรอบ
// publish-all.ps1 (ดู comment ที่นั่น) log ไว้ตรงนี้เพื่อยืนยันได้ทันทีว่า instance ที่กำลังรันอยู่จริง
// เป็น build ล่าสุดที่ deploy ไปหรือเปล่า โดยไม่ต้องเดา/เชื่อแค่ log ว่า "install สำเร็จ"
StartupDiagnostics.WriteLine($"FileVersion จริงของ .exe ที่กำลังรันอยู่นี้: {System.Diagnostics.FileVersionInfo.GetVersionInfo(Environment.ProcessPath!).FileVersion}");
StartupDiagnostics.WriteLine($"Environment.CurrentDirectory (raw, ตอน process เริ่ม): {Environment.CurrentDirectory}");
StartupDiagnostics.WriteLine($"AppContext.BaseDirectory (ตำแหน่ง .exe จริงเสมอ): {AppContext.BaseDirectory}");

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    // สำคัญที่สุด: บังคับ ContentRootPath ให้เป็นตำแหน่ง .exe จริงเสมอ แทนที่จะปล่อยให้
    // WebApplication.CreateBuilder ใช้ Directory.GetCurrentDirectory() (ซึ่งตอนรันเป็น
    // Windows Service มักจะเป็น %SystemRoot%\System32 ไม่ใช่ install path) - ถ้าไม่ fix ตรงนี้
    // appsettings.json จะหาไม่เจอ (config โหลดแบบ optional เงียบๆ ไม่ throw) แล้ว ServerSettings
    // จะ fallback ไปใช้ default ในโค้ด (BaseUrl = http://localhost:8787) แทนค่าจริงเสมอ
    ContentRootPath = AppContext.BaseDirectory
});

StartupDiagnostics.WriteLine($"builder.Environment.ContentRootPath (ที่ใช้หา appsettings.json จริง): {builder.Environment.ContentRootPath}");
var expectedAppSettingsPath = Path.Combine(builder.Environment.ContentRootPath, "appsettings.json");
StartupDiagnostics.WriteLine($"คาดว่า appsettings.json อยู่ที่: {expectedAppSettingsPath} (มีอยู่จริงไหม: {File.Exists(expectedAppSettingsPath)})");

// ---- เสริม file logger เข้ากับ logging pipeline ปกติ (console/debug/eventlog ของ host เดิม) ----
// จำเป็นเพราะตอนรันเป็น Windows Service ไม่มี console attach ทำให้ log ผ่าน console/debug
// หายไปเงียบๆ ไฟล์นี้เปิดดูได้เสมอไม่ว่าจะรันแบบ console ตรงๆ หรือเป็น service จริง
var agentLogPath = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
    "OnionProcOparetor", "Agent", "logs", "agent.log");
builder.Logging.AddProvider(new FileLoggerProvider(agentLogPath));
StartupDiagnostics.WriteLine($"ILogger ทั้งหมด (รวม Worker/ServerClient) จะถูกเขียนไปที่ไฟล์นี้ด้วย: {agentLogPath}");

// ---- Local API ฟังแค่ localhost เท่านั้น (ไม่เปิดให้เครื่องอื่นในเครือข่ายเข้าถึง) ----
// ใช้สำหรับ AgentTray ของเครื่องเดียวกันเรียกดูสถานะเท่านั้น
builder.WebHost.ConfigureKestrel(options =>
{
    options.Listen(System.Net.IPAddress.Loopback, 8788);
});

// ---- ผูก ServerSettings เข้ากับ appsettings.json ----
var serverSettings = builder.Configuration.GetSection("ServerSettings").Get<ServerSettings>()
    ?? new ServerSettings();
StartupDiagnostics.WriteLine($"ServerSettings:BaseUrl ที่อ่านได้จาก appsettings.json: '{serverSettings.BaseUrl}'");

var envBaseUrlOverride = Environment.GetEnvironmentVariable("ONIONPROC_SERVER_BASE_URL");
StartupDiagnostics.WriteLine($"ENV ONIONPROC_SERVER_BASE_URL: '{envBaseUrlOverride}'");

var resolvedBaseUrl = envBaseUrlOverride;
if (string.IsNullOrWhiteSpace(resolvedBaseUrl))
{
    resolvedBaseUrl = serverSettings.BaseUrl;
}

if (string.IsNullOrWhiteSpace(resolvedBaseUrl))
{
    resolvedBaseUrl = "http://localhost:8787";
}

StartupDiagnostics.WriteLine($"resolvedBaseUrl สุดท้ายที่ agent จะใช้ poll จริง: '{resolvedBaseUrl}'");

builder.Services.Configure<ServerSettings>(options =>
{
    options.BaseUrl = resolvedBaseUrl;
    options.PollIntervalSeconds = serverSettings.PollIntervalSeconds;
    options.FallbackBaseUrl = serverSettings.FallbackBaseUrl;
});

// ---- ผูก HttpClient สำหรับคุยกับ Server กลาง ----
// BaseAddress ไม่ได้ set ตรงนี้อีกต่อไป (เดิม set ผ่าน closure ปิด resolvedBaseUrl) - ย้ายไปให้
// ServerClient's constructor เป็นคน seed เอง จาก IOptions<ServerSettings> เพื่อให้ ServerClient เป็น
// เจ้าของเดียวของ "กำลังชี้ไป URL ไหนอยู่" (จำเป็นสำหรับรองรับสลับไป FallbackBaseUrl ทีหลัง)
// WP1 (2026-10-30) - HTTPS: ตั้งใจไม่ override ServerCertificateCustomValidationCallback ที่นี่
// BaseUrl ใช้ https:// ได้ตรงๆ (แค่เปลี่ยน scheme ใน appsettings.json) โดยพึ่ง default TLS validation
// ของ .NET เอง (เชื่อถือผ่าน Windows trust store เท่านั้น) - MSI ของ Agent ติดตั้ง self-signed cert ของ
// Server ลง LocalMachine\Root ตอน install แล้ว (ดู installer/CustomActions/setup-client.ps1's
// Install-ServerCertificate + Server's CertificateManager/SecurityEndpoints) เครื่องที่ยังไม่ได้ลง cert
// นี้ (MSI เก่า/ลงไม่สำเร็จ) จะต่อ HTTPS ไม่ได้ทันที (TLS handshake fail ชัดเจน ไม่ fallback เงียบๆ ไป
// http) - ถ้าจะสลับไปใช้ pin thumbprint แบบ Console ในอนาคต ต้องเพิ่ม handler ตรงนี้เอง
// H1/H2 (hotfix pilot 2026-11-10): state "ชี้ Server ไหนอยู่" เป็น singleton ตัวเดียวที่ ServerClient
// ทุก instance (transient) ใช้ร่วมกัน · call ทั่วไป timeout 10 วิ (บังคับใน ServerRequestTimeoutHandler)
// แต่ดาวน์โหลด/อัปโหลดไฟล์ใหญ่ได้ 5 นาที (HttpClient.Timeout เป็นเพดาน)
builder.Services.AddSingleton<ServerEndpointState>();
builder.Services.AddTransient<ServerRequestTimeoutHandler>();
builder.Services.AddHttpClient<ServerClient>((serviceProvider, client) =>
{
    client.Timeout = ServerRequestTimeoutHandler.LongTimeout;
}).AddHttpMessageHandler<ServerRequestTimeoutHandler>();

// ---- State แบบ in-memory ที่ Worker เขียน, local API อ่าน ----
builder.Services.AddSingleton<ClientState>();

// ---- Command processing (SignalR real-time + poll fallback ใช้ logic เดียวกัน) ----
// safety net: สตาร์ท AgentTray ใหม่ใน user session ถ้าติดต่อไม่ได้ (นักเรียนปิดทิ้ง/ไม่เคยรัน)
// singleton เพราะ AgentTrayRecoveryService เก็บ cooldown ไว้ใน state ของตัวเอง
builder.Services.AddSingleton<UserSessionLauncher>();
builder.Services.AddSingleton<AgentTrayRecoveryService>();

// ---- WP2b: shared secret ของ loopback API (8788) - สุ่มใหม่ทุกครั้งที่ Agent เริ่ม เก็บใน memory
// เท่านั้น ใช้ปิด /vnc/session-result และ /processes/list-result ด้านล่าง (ดู LoopbackSecret.cs
// ว่าทำไมแยกเป็นคลาสเดี่ยวๆ ไม่มี dependency อื่น - ต้องเป็น singleton เพราะต้องเป็นค่าเดียวกันตลอดอายุ
// Agent process ทั้งฝั่งที่ AgentTrayNotifier ส่งออกไป และฝั่งที่ endpoint ด้านล่างตรวจรับเข้ามา) ----
builder.Services.AddSingleton<LoopbackSecret>();

builder.Services.AddSingleton<AgentTrayNotifier>();

// รายงาน "ผลจริง" ของ command กลับ Server (SignalR ก่อน ไม่ได้ค่อย HTTP) - ต้องเป็น singleton
// เพราะ LabHubConnection มา set SignalRSender ให้ทีหลังตอน StartAsync (ดู CommandResultReporter
// เรื่องการตัด circular dependency ระหว่าง CommandProcessor กับ LabHubConnection)
builder.Services.AddSingleton<CommandResultReporter>();

builder.Services.AddSingleton<CommandProcessor>();

// ---- SignalR hub connection - ชั้นเสริมคู่ขนานกับ poll loop เดิม (ไม่แทนที่) ----
builder.Services.AddSingleton<LabHubConnection>();

// ---- Bypass toggle (Stable 1 เรื่องที่ 2) - state อยู่ใน memory ของ Agent process เท่านั้น
// (ไม่ persist) BypassCoordinator เป็นจุดเดียวที่ toggle จริง (ตัด/ต่อ LabHubConnection) เรียกจาก
// POST /bypass/set ข้างล่าง ----
// AddHttpClient() เปล่าๆ (ไม่ใช่ typed client) เพราะ BypassCoordinator ต้องเป็น Singleton (ถือ
// _activeStaffSessionToken + semaphore ข้ามทุก request) แต่ AddHttpClient<TClient>() ปกติ register
// TClient เป็น Transient - ใช้ IHttpClientFactory.CreateClient() ใน constructor แทน (WP2, 2026-10-30)
builder.Services.AddHttpClient();
builder.Services.AddSingleton<AgentBypassState>();
builder.Services.AddSingleton<BypassCoordinator>();

// ---- VNC session "หลังบ้าน" ฝั่ง Agent (port discovery + firewall + state เท่านั้น - ไม่ spawn
// winvnc.exe เองอีกต่อไป ย้ายไปที่ AgentTray แล้วเพราะ Session 0 isolation ทำให้ Agent capture หน้าจอ
// ไม่ได้เลย ดู comment เต็มใน VncSessionManager.cs) ไม่ใช่ IHostedService อีกต่อไปเช่นกัน (ไม่มี
// subprocess ให้ต้อง stop ตอน Agent หยุดแล้ว) ----
builder.Services.AddSingleton<VncSessionManager>();

// ---- รองรับ Windows Service host ----
builder.Services.AddWindowsService();

// ---- Program Control (2026-08-31) - ตาข่ายรับโปรแกรมที่ระบบ rule เดิมมองไม่เห็น ----
// singleton เพราะถือ blocklist + cache ผลจำแนกไว้ในหน่วยความจำข้ามทุกรอบ scan
builder.Services.AddSingleton<ProgramFingerprinter>();
builder.Services.AddSingleton<ProgramControlService>();
builder.Services.AddSingleton<WebsiteControlService>();

// ---- ป้องกันการเลี่ยง (WP2-1, 2026-10-31) - ไม่ register RegistryKey แยก: constructor ใช้ Registry.LocalMachine
// เป็น default parameter เองเวลาไม่มีใคร inject (ดู BrowserHardeningService) ----
builder.Services.AddSingleton<BrowserHardeningService>();

// ---- รอบสอบ (M1-2, 2026-11-11) - เก็บสถานะ/allow-list ใน memory เท่านั้น (disk freeze) แทน ExamModeState เดิม ----
builder.Services.AddSingleton<ExamState>();
builder.Services.AddSingleton<ExamEventReporter>();

// ---- ประวัติเว็บ (WP2-4, 2026-10-31) - singleton เพราะถือ cursor (ตำแหน่งอ่าน History ล่าสุด) ของแต่ละ
// browser ไว้ใน memory ข้ามทุกรอบเก็บ (ดู comment เต็มใน WebHistoryCollectionService.cs) ----
builder.Services.AddSingleton<WebHistoryCollectionService>();

// ---- รหัสฉุกเฉิน TOTP (WP3-4, 2026-10-31) - singleton เพราะถือ queue ของการใช้รหัสที่ยังไม่ได้ส่งขึ้น
// Server ไว้ใน memory ข้าม request/loop iteration ทั้งหมด (ดู comment เต็มใน EmergencyCodeService.cs
// ว่าทำไมแยก hosted service ของตัวเอง ไม่เกาะ Worker.cs/ServerClient.cs ที่ WP3-3 กำลังแก้พร้อมกันอยู่) ----
builder.Services.Configure<EmergencySettings>(builder.Configuration.GetSection("EmergencySettings"));
builder.Services.AddSingleton<EmergencyCodeService>();
builder.Services.AddHostedService<EmergencyCodeUploadService>();

// ---- ผูก Worker เป็น background service หลัก ----
builder.Services.AddHostedService<Worker>();

// ---- Tamper protection (2026-08-31) ----
// เขียน heartbeat ให้ agent-watchdog.ps1 อ่าน + สร้าง Scheduled Task ของ watchdog คืนถ้าถูกลบ
// เป็น hosted service แยกจาก Worker โดยตั้งใจ: ถ้า Worker ตายเพราะบั๊กใดๆ heartbeat ต้องหยุด
// ตามไปด้วยเพื่อให้ watchdog เห็นและ reboot - ถ้ารวมไว้ใน Worker เดียวกันก็ยังได้ผลเหมือนกัน
// แต่แยกไว้ทำให้ทั้ง 2 เรื่องอ่านแยกกันได้ และปิดตัวใดตัวหนึ่งตอน debug ได้โดยไม่กระทบอีกตัว
builder.Services.AddHostedService<TamperProtectionService>();

// ---- เฝ้าดูว่าเส้นทางสำรอง (Tailscale) ยังใช้ได้จริง (2026-08-31) ----
// node key ของ Tailscale อยู่บนไดรฟ์ที่ถูก Reboot Restore Rx freeze เหมือนกัน = หายทุก reboot
// ถ้าไม่ได้ enroll ตอนที่ freeze ปิดอยู่ - service นี้ทำให้ "พังเงียบ" กลายเป็น "พังแล้วมีคนรู้"
// ปิดตัวเองทันทีถ้าไม่ได้ตั้ง FallbackBaseUrl ไว้ (ไม่ได้ใช้ Tailscale ก็ไม่ต้องเตือน)
builder.Services.AddHostedService<TailscaleHealthService>();

var app = builder.Build();

StartupDiagnostics.WriteLine("Host build เสร็จแล้ว กำลัง Run()...");

// ---- Local API endpoints (สำหรับ AgentTray เท่านั้น) ----

app.MapGet("/status", (ClientState state, AgentBypassState bypassState, ServerClient serverClient, ExamState examState, EmergencyCodeService emergencyCode) =>
{
    return Results.Ok(new
    {
        machineName = state.MachineName,
        clientGuid = state.ClientGuid,
        isEnabled = state.IsEnabled,
        rulesCount = state.RulesCount,
        lastPollAt = state.LastPollAt,
        lastPollSucceeded = state.LastPollSucceeded,
        // เพิ่มไว้เพื่อ debug โดยตรง: ยิง GET http://localhost:8788/status แล้วดู serverBaseUrl
        // ตรงนี้ได้เลยว่า agent ตัวที่กำลังรันอยู่จริงใช้ BaseUrl อะไร (ไม่ใช่แค่ config ตอน startup -
        // อ่านจาก ServerClient.ActiveBaseUrl ที่เป็นค่าจริงหลังสลับไป fallback แล้วด้วย)
        serverBaseUrl = serverClient.ActiveBaseUrl,
        usingFallback = serverClient.IsUsingFallback,
        bypassed = bypassState.IsBypassed,
        // รอบสอบ (M1-2) - ให้ AgentTray ดึงตอนเพิ่งเริ่มทำงาน (push ผ่าน pipe ส่งแค่ตอนสถานะเปลี่ยน) และใช้เป็น
        // heartbeat ว่ายังต้องมี Exam Shell อยู่ไหม · เกณฑ์เดียวกับ Worker (ExamState.LockdownActive) ไม่ดู bypass/enabled
        examActive = examState.LockdownActive,
        examRoundId = examState.LockdownActive ? examState.Current?.RoundId : null,
        // Sign-in (WP3-3, 2026-10-31) - ให้ AgentTray ดึงค่านี้ได้ตอนเพิ่งเริ่มทำงาน (เหตุผลเดียวกับ
        // examModeExpiresAtUtc ด้านบน - push ผ่าน pipe ส่งแค่ตอน "สถานะเปลี่ยน" เท่านั้น) เกณฑ์เดียวกับ
        // Worker's effectiveRequireLogin เป๊ะๆ (bypass/enforcement ปิดอยู่ = ไม่บังคับ login) - รวม
        // !emergencyCode.IsUnlockActive ด้วย (WP3-4b, 2026-10-31) ให้ StudentLoginWindow เห็นผลปลดฉุกเฉิน
        // ได้ทันทีที่ poll /status รอบถัดไปของตัวเอง ไม่ต้องรอ push จาก Worker (เร็วกว่า เพราะ
        // StudentLoginWindow poll ทุก 5 วิ ส่วน Worker ส่ง push ทุก 10 วิ)
        requireLogin = !bypassState.IsBypassed && state.IsEnabled && state.RequireLogin && state.Modules.SignInEnabled && !emergencyCode.IsUnlockActive,
        // M0-4 - ให้ AgentTray ซ่อนปุ่มยกมือตอนเริ่มทำงานเมื่อโมดูลสอนปิด
        teachingEnabled = state.Modules.TeachingEnabled,
        loginScreenMessage = state.LoginScreenMessage,
        lockScreenDefaultMessage = state.LockScreenDefaultMessage,
        autoLogoutIdleMinutes = state.AutoLogoutIdleMinutes,
        currentStudentCode = state.CurrentStudentCode,
        currentStudentName = state.CurrentStudentName,
        // ยกมือ (WP4-2, 2026-11-01 - แก้ตาม feedback ก่อน merge) - ให้ RaiseHandBadgeWindow poll ค่านี้
        // ถี่กว่ารอบ poll ปกติของ Worker (ทุก ~5 วิ) แล้วปิดตัวเองเมื่อ raisedHand กลายเป็น false (ครูกด
        // "ไปช่วยแล้ว"/ล้างคิวจาก Console) โดยไม่ต้องมีช่องทาง push ใหม่ - เหตุผลเดียวกับ requireLogin ด้านบน
        raisedHand = state.RaisedHand,
        raiseHandQueuePosition = state.RaiseHandQueuePosition,
        // รหัสฉุกเฉิน (WP3-4b, 2026-10-31) - ให้ StudentLoginWindow รู้ว่าเครื่องนี้ตั้งค่า secret ไว้
        // หรือยัง (เปิด/ปิดลิงก์ "รหัสฉุกเฉิน") โดยไม่ต้องยิง GET /emergency/status แยกอีกครั้ง
        emergencyCodeConfigured = emergencyCode.IsConfigured
    });
});

app.MapGet("/logs/recent", (ClientState state) =>
{
    return Results.Ok(state.GetRecentLogs());
});

// ---- AgentTray เรียกกลับมาที่นี่หลัง start winvnc.exe เอง (ต้องทำจาก AgentTray เพราะรันใน user
// session จริง - Agent เอง Session 0 capture หน้าจอไม่ได้เลย ดู comment เต็มใน VncSessionManager.cs) -
// loopback เท่านั้น (ConfigureKestrel ผูก 127.0.0.1 ไว้แล้วด้านบน) แต่ "loopback เท่านั้น" ไม่ได้แปลว่า
// "เฉพาะ AgentTray" - process อื่นบนเครื่องเดียวกัน (เช่นนักเรียนเขียน script เอง) ยิง POST ตรงมาที่นี่
// ได้เหมือนกันโดยไม่ต้องผ่าน AgentTray เลย แล้วใส่ PID ปลอมให้ Agent (รันเป็น SYSTEM) เปิด firewall
// rule ให้ได้ (WP2b, 2026-10-30) - ตอนนี้บังคับตรวจ LoopbackSecret ก่อนทุกครั้ง (401 ถ้าไม่มี/ผิด) ----
app.MapPost("/vnc/session-result", async (VncSessionResultRequest request, CommandProcessor commandProcessor, LoopbackSecret loopbackSecret, CancellationToken ct) =>
{
    if (!loopbackSecret.Matches(request.Secret))
    {
        return Results.Unauthorized();
    }

    await commandProcessor.HandleVncSessionResultAsync(
        request.RequestingConsoleSessionId, request.Success, request.Pid, request.Password, request.FailureReason, ct);
    return Results.Ok();
});

// ---- AgentTray เรียกกลับมาที่นี่หลังสแกนโปรแกรมที่มีหน้าต่างอยู่บน desktop เสร็จ (ต้องทำจาก
// AgentTray เพราะรันใน user session จริง - เหตุผลเดียวกับ /vnc/session-result ด้านบน) - loopback
// เท่านั้น รับ Processes เป็น JsonElement ดิบแล้ว forward เป็น raw JSON string ต่อไปเลย ไม่ต้องมี
// RunningProcessDto ฝั่ง Agent เพราะ Agent แค่ relay ผ่านมือ ไม่ได้อ่าน field ไหนเลย - เช็ค LoopbackSecret
// ก่อนเหมือนกับ /vnc/session-result ด้านบน (เหตุผลเดียวกัน WP2b) ----
app.MapPost("/processes/list-result", async (RunningProcessesResultRequest request, CommandProcessor commandProcessor, LoopbackSecret loopbackSecret, CancellationToken ct) =>
{
    if (!loopbackSecret.Matches(request.Secret))
    {
        return Results.Unauthorized();
    }

    var processListJson = request is { Success: true, Processes: not null }
        ? request.Processes.Value.GetRawText()
        : null;

    await commandProcessor.HandleRunningProcessesResultAsync(
        request.RequestingConsoleSessionId, request.Success, processListJson, request.FailureReason, ct);
    return Results.Ok();
});

// ---- AgentTray รายงานเหตุการณ์ของ Exam Shell (ปิด/เปิดใหม่) ให้ Agent ส่งขึ้น Server (M1-2) ----
// ShellClosed / ShellRestarted · ตรวจ LoopbackSecret เหมือน endpoint อื่นที่ Tray เรียก · ไม่มีรอบสอบ = ไม่ส่ง
app.MapPost("/exam/shell-event", async (ExamShellEventRequest request, ExamEventReporter reporter, LoopbackSecret loopbackSecret, CancellationToken ct) =>
{
    if (!loopbackSecret.Matches(request.Secret))
    {
        return Results.Unauthorized();
    }

    if (request.Type is not ("ShellClosed" or "ShellRestarted" or "Note"))
    {
        return Results.BadRequest(new { error = "unknown_type" });
    }

    var sent = await reporter.ReportAsync(request.Type, request.Detail, null, ct);
    return Results.Ok(new { sent });
});

// ---- AgentTray toggle "Bypass" จากหน้า Status ----
// WP2 (2026-10-30): เดิม login-gate ของ AgentTray + loopback ถือว่าพอแล้ว ("ไม่ต้อง auth เพิ่มที่นี่")
// แต่จริงๆ ไม่พอ - process อื่นบนเครื่องเดียวกันยิง POST ตรงมาที่ loopback นี้ได้เหมือนกัน ไม่ต้องผ่าน
// login ของ AgentTray เลย ตอนนี้บังคับแนบ staffSessionToken ที่ Server ออกให้ (ตรวจที่ BypassCoordinator)
app.MapPost("/bypass/set", async (BypassSetRequest request, BypassCoordinator coordinator) =>
{
    var result = await coordinator.SetBypassedAsync(request.Bypassed, request.StaffSessionToken);

    if (result.ErrorMessage is not null)
    {
        return Results.Json(
            new { bypassed = result.Bypassed, error = result.ErrorMessage },
            statusCode: StatusCodes.Status401Unauthorized);
    }

    return Results.Ok(new { bypassed = result.Bypassed });
});

// ---- AgentTray แจ้ง Agent ว่านักเรียนคนไหน login/logout อยู่ที่เครื่องนี้ตอนนี้ (WP3-3, 2026-10-31) ----
// AgentTray เป็นคนคุยกับ Server โดยตรงสำหรับ login/logout นักเรียนเอง (/api/students/login ฯลฯ - ไม่ผ่าน
// Agent loopback เลย ดู StudentAuthEndpoints.cs ฝั่ง Server) endpoint นี้แค่ "แจ้งให้ Agent รู้" เพื่อ
// แนบ studentCode ไปกับ poll (ดู ServerClient.PollAsync) และโชว์ใน /status เท่านั้น - ไม่ validate/ไม่
// เชื่อ AgentTray 100% เหมือน endpoint อื่นๆ ที่ loopback (ไม่มี secret แนบเพราะไม่กระทบความปลอดภัยอะไร
// เลยถ้าใครยิงค่าผิดเข้ามา - ผลที่สุดคือ log/poll มี studentCode ผิด ไม่ได้เปิดช่องให้ bypass อะไร)
app.MapPost("/student-session", (StudentSessionSetRequest request, ClientState state) =>
{
    if (request.LoggedIn)
    {
        state.SetCurrentStudent(request.StudentCode, request.StudentName);
    }
    else
    {
        state.ClearCurrentStudent();
    }

    return Results.Ok();
});

// ---- รหัสฉุกเฉิน (WP3-4, 2026-10-31) - AgentTray's EmergencyWindow เรียกมาที่นี่ ไม่ต้อง auth
// เพิ่มเติม (loopback เท่านั้น เหมือน /status - รหัส TOTP เองเป็นตัวพิสูจน์สิทธิ์อยู่แล้ว ไม่เหมือน
// /bypass/set ที่ไม่มี proof อะไรเลยถ้าไม่มี token) ----
app.MapPost("/emergency/verify", (EmergencyVerifyRequest request, EmergencyCodeService emergencyCode) =>
{
    var unlocked = emergencyCode.TryUnlock(request.Code);
    return Results.Ok(new { unlocked, unlockedAtUtc = emergencyCode.LastUnlockedAtUtc });
});

app.MapGet("/emergency/status", (EmergencyCodeService emergencyCode) =>
{
    return Results.Ok(new { configured = emergencyCode.IsConfigured, lastUnlockedAtUtc = emergencyCode.LastUnlockedAtUtc });
});

// ---- ยกมือขอความช่วยเหลือ (WP4-2, 2026-11-01) - ตาม docs/wireframes/tc-raisehand.dc.html ----
// AgentTray เป็นคนรันเป็น user session จริง ไม่มี secret แนบ (เหมือน /bypass/set เดิมก่อน WP2 - ความเสี่ยง
// ต่ำ: อย่างมากก็ปลอมแจ้งยกมือ/ยกเลิกของเครื่องตัวเอง) Agent แค่ส่งต่อให้ Server ตรงๆ ผ่าน ServerClient
// ที่แนบ X-Agent-Guid/X-Agent-Secret ของเครื่องนี้ให้เองอยู่แล้วทุก request (ดู ServerClient constructor)
app.MapPost("/raisehand/send", async (RaiseHandSendLoopbackRequest request, ServerClient serverClient, CancellationToken ct) =>
{
    var result = await serverClient.SendRaiseHandAsync(request.Reason, request.Note, ct);
    if (result is null)
    {
        return Results.Json(new { success = false, error = "ติดต่อ Server ไม่ได้" }, statusCode: StatusCodes.Status502BadGateway);
    }

    return Results.Ok(result);
});

app.MapPost("/raisehand/cancel", async (ServerClient serverClient, CancellationToken ct) =>
{
    var success = await serverClient.CancelRaiseHandAsync(ct);
    return Results.Ok(new { success });
});

// ---- AgentTray อัปโหลดไฟล์ที่นักเรียนเลือกส่ง (WP4-3, 2026-11-01) - "เก็บไฟล์" ตาม
// docs/wireframes/tc-files.dc.html ต้องทำจาก AgentTray เพราะมีแต่ user session เท่านั้นที่เปิด
// OpenFileDialog ให้นักเรียนเลือกไฟล์ได้ (Agent เอง Session 0 ไม่มี desktop) - Agent แค่ relay bytes
// ต่อขึ้น Server ตรงๆ ผ่าน ServerClient ที่แนบ agent secret ของเครื่องนี้ให้เองอยู่แล้วทุก request
// (ดู ServerClient constructor) ตรวจ LoopbackSecret ก่อนเหมือน /vnc/session-result ด้านบน (WP2b) ----
app.MapPost("/files/collect-result", async (HttpRequest request, ServerClient serverClient, LoopbackSecret loopbackSecret, CancellationToken ct) =>
{
    // อนุญาต request body ใหญ่กว่า default เท่าที่ loopback นี้ต้องรับไหว - การบังคับ cap จริง (ตัง
    // ค่าได้ผ่าน FileTransferOptions) อยู่ที่ Server เท่านั้น (ดู FileTransferEndpoints POST .../upload)
    // Agent เป็นแค่ตัวกลาง relay เฉยๆ ไม่ต้องรู้ค่า cap จริงเลย
    var sizeFeature = request.HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
    if (sizeFeature is not null && !sizeFeature.IsReadOnly)
    {
        sizeFeature.MaxRequestBodySize = 200L * 1024 * 1024;
    }

    if (!request.HasFormContentType)
    {
        return Results.BadRequest(new { success = false, error = "ต้องส่งเป็น multipart/form-data" });
    }

    var form = await request.ReadFormAsync(ct);

    if (!loopbackSecret.Matches(form["secret"]))
    {
        return Results.Unauthorized();
    }

    if (!int.TryParse(form["jobId"], out var jobId) || jobId <= 0)
    {
        return Results.BadRequest(new { success = false, error = "ไม่มี jobId ที่ถูกต้อง" });
    }

    var file = form.Files["file"];
    if (file is null || file.Length == 0)
    {
        return Results.BadRequest(new { success = false, error = "ไม่มีไฟล์แนบมา" });
    }

    byte[] bytes;
    using (var ms = new MemoryStream())
    {
        await file.CopyToAsync(ms, ct);
        bytes = ms.ToArray();
    }

    var (success, error) = await serverClient.UploadCollectedFileAsync(jobId, file.FileName, bytes, ct);
    return Results.Ok(new { success, error });
});

app.Run();

internal sealed record VncSessionResultRequest(string RequestingConsoleSessionId, bool Success, int Pid, string? Password, string? FailureReason, string? Secret);
internal sealed record RunningProcessesResultRequest(string RequestingConsoleSessionId, bool Success, System.Text.Json.JsonElement? Processes, string? FailureReason, string? Secret);
internal sealed record ExamShellEventRequest(string Type, string? Detail, string? Secret);
internal sealed record BypassSetRequest(bool Bypassed, string? StaffSessionToken = null);
internal sealed record StudentSessionSetRequest(bool LoggedIn, string? StudentCode = null, string? StudentName = null);
internal sealed record EmergencyVerifyRequest(string? Code);
