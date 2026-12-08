using Microsoft.EntityFrameworkCore;
using OnionProcOparetor.Server.Data;
using OnionProcOparetor.Server.Endpoints;
using OnionProcOparetor.Server.Exam;
using OnionProcOparetor.Server.Models;
using OnionProcOparetor.Server.Services;

// ---- Diagnostic เขียนไฟล์ตรงๆ ตั้งแต่บรรทัดแรกสุด (ก่อน WebApplication.CreateBuilder) ----
// เหตุผลเดียวกับ OnionProcOparetor.Agent: ตอนรันเป็น Windows Service ไม่มี console ให้ดู
// เลยต้องมีที่เขียน diagnostic ไว้ก่อน ILogger จะพร้อมใช้งาน
StartupDiagnostics.WriteLine("==================================================");
StartupDiagnostics.WriteLine($"OnionProcOparetor.Server starting - PID {Environment.ProcessId}");
StartupDiagnostics.WriteLine($"Environment.CurrentDirectory (raw, ตอน process เริ่ม): {Environment.CurrentDirectory}");
StartupDiagnostics.WriteLine($"AppContext.BaseDirectory (ตำแหน่ง .exe จริงเสมอ): {AppContext.BaseDirectory}");

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    // บังคับ ContentRootPath ให้เป็นตำแหน่ง .exe จริงเสมอ (เหมือน Agent) กัน appsettings.json
    // หาไม่เจอเงียบๆ ถ้า Windows Service ตั้ง working directory เป็นอย่างอื่น
    ContentRootPath = AppContext.BaseDirectory
});

StartupDiagnostics.WriteLine($"builder.Environment.ContentRootPath: {builder.Environment.ContentRootPath}");

// ---- เสริม file logger เข้ากับ logging pipeline ปกติ - เปิดดูได้เสมอไม่ว่าจะรันแบบ console
// ตรงๆ หรือเป็น Windows Service จริง (ต่างจาก console/debug provider ที่หายไปเงียบๆ ตอนเป็น service) ----
var serverLogPath = Path.Combine(StartupDiagnostics.DataRoot, "Server", "logs", "server.log");
var fileLoggerProvider = new FileLoggerProvider(serverLogPath);
builder.Logging.AddProvider(fileLoggerProvider);
StartupDiagnostics.WriteLine($"ILogger ทั้งหมดจะถูกเขียนไปที่ไฟล์นี้ด้วย: {serverLogPath}");

// ---- ตั้งค่า Kestrel ให้ฟัง port ตามที่กำหนดใน appsettings.json ----
var serverPort = builder.Configuration.GetValue<int>("Server:Port", 8787);

// ---- HTTPS ด้วย self-signed certificate (WP1, 2026-10-30) ----
// สร้าง/โหลด cert ก่อน builder.Build() เพราะ ConfigureKestrel ด้านล่างต้องมี X509Certificate2 พร้อมใช้
// ตั้งแต่ตอนนั้น (ไม่ใช่รอ DI พร้อมก่อน) - cert เก็บไว้ที่ %ProgramData%\OnionProcOparetor\cert\ อยู่รอด
// ข้าม restart (ดู CertificateManager) register ตัวเดิมนี้เป็น singleton ด้วยเพื่อให้ SecurityEndpoints
// (ดึง .cer/thumbprint ไปแจก client) ใช้ instance เดียวกัน ไม่ต้องโหลดไฟล์ซ้ำ
var certDirectory = Path.Combine(StartupDiagnostics.DataRoot, "cert");
var certificateManager = CertificateManager.LoadOrCreate(certDirectory);
builder.Services.AddSingleton(certificateManager);
StartupDiagnostics.WriteLine($"[HTTPS] ใช้ certificate Thumbprint: {certificateManager.Thumbprint} (เก็บที่ {certDirectory})");

// Https port แยกจาก Port (http) เสมอ - Kestrel ผูก UseHttps() ให้ port ใดต้อง "เป็น https เท่านั้น"
// ทั้ง port นั้น จะ serve ทั้งสอง protocol บน port เดียวกันไม่ได้ (ไม่เหมือน browser ที่ sniff ALPN ได้
// เอง) ดีฟอลต์ 8843 ตั้งใจเลี่ยงเลขที่ใกล้ Agent loopback (8788) กัน dev เผลอรันชนกันบนเครื่องเดียว
var httpsPort = builder.Configuration.GetValue<int>("Server:HttpsPort", 8843);

// "ยอมรับ HTTP เดิม" ช่วงย้ายระบบ (ดู docs/roadmap.md หัวข้อ "เครือข่ายและความปลอดภัย") - true = ฟังทั้ง
// HTTP (port เดิม) และ HTTPS คู่กัน, false = ฟังแค่ HTTPS อย่างเดียว (ปิด HTTP ทิ้งถาวรตอนย้ายระบบเสร็จแล้ว)
var allowHttp = builder.Configuration.GetValue<bool>("Security:AllowHttp", true);

// อายุของคำสั่งประเภท "เหตุการณ์" (Shutdown/Restart/Lock/...) - ดู CommandExpiry สำหรับเหตุผลเต็ม
// ค่าที่ตั้งผิด (0 หรือติดลบ) จะทำให้ทุกคำสั่งหมดอายุทันทีที่สร้าง = สั่งอะไรไม่ได้เลยทั้งห้อง
// จึงตกกลับไปใช้ค่า default แทนที่จะเชื่อ config ดื้อ ๆ (pattern เดียวกับ CommandResultTimeoutService)
var configuredCommandLifetime = builder.Configuration.GetValue<int>(
    "CommandTracking:EventCommandLifetimeSeconds",
    (int)CommandExpiry.EventCommandLifetime.TotalSeconds);
var eventCommandLifetime = configuredCommandLifetime > 0
    ? TimeSpan.FromSeconds(configuredCommandLifetime)
    : CommandExpiry.EventCommandLifetime;
builder.WebHost.ConfigureKestrel(options =>
{
    if (allowHttp)
    {
        options.ListenAnyIP(serverPort); // ฟังทุก network interface เพื่อให้ client/console เครื่องอื่นต่อเข้ามาได้ (HTTP เดิม - ปิดได้ผ่าน Security:AllowHttp=false)
    }

    // HTTPS (WP1, 2026-10-30) - ใช้ self-signed cert ที่ CertificateManager สร้าง/โหลดไว้ด้านบนแล้ว
    options.ListenAnyIP(httpsPort, listenOptions => listenOptions.UseHttps(certificateManager.Certificate));

    // จำกัดขนาด request body (2026-08-31, จาก security audit) - default ของ Kestrel คือ ~30MB
    // ไม่มี endpoint ไหนในระบบนี้รับ payload ใหญ่กว่าหลักร้อย KB เลย (ใหญ่สุดคือ process list ที่
    // relay ผ่าน /api/commands/{id}/result) แต่ /api/logs กับ /api/tamper-report ไม่ต้อง auth
    // ทำให้ 30MB ต่อ request กลายเป็นเครื่องมือถมดิสก์/กิน RAM ที่ยิงจากเครื่องไหนใน LAN ก็ได้
    options.Limits.MaxRequestBodySize = 4 * 1024 * 1024;
});

// ---- ไฟล์ DB ทุกไฟล์ (M0-1, 2026-11-10) ----
// registry อยู่ที่ Data/DbModules.cs: core.db / website.db / signin.db / teaching.db / activitylog.db
// 1 โมดูล = 1 DbContext = 1 ไฟล์ .db (connection string ของแต่ละไฟล์ตั้งทับได้ด้วย ConnectionStrings__XxxConnection)
// AddAll สร้างโฟลเดอร์เก็บ DB ถ้ายังไม่มี + ปรับ connection string ให้ทนการเขียนพร้อมกัน (busy timeout 30 วิ -
// เดิมอยู่ในไฟล์นี้ ดูเหตุผลเต็มที่ DbModules.WithConcurrencySettings) แล้วลงทะเบียน DbContext เข้า DI
DbModules.AddAll(builder.Services, builder.Configuration);

// ---- สวิตช์เปิด/ปิดโมดูล (M0-1) - cache ในหน่วยความจำ อ่านจาก core.db ----
builder.Services.AddSingleton<ModuleService>();
builder.Services.AddExamModule(); // M1-1: โมดูล Exam (Exam/ExamModule.cs)

// ---- Activity Log: DB แยกต่างหาก (activitylog.db) เพราะคาดว่า volume จะสูงกว่า
// (audit ทุก action ของครู + ทุก agent connect/disconnect + ทุก warning/error) และมี auto-cleanup
// ทุก 7 วัน (ดู ActivityLogCleanupService) ----
builder.Services.AddScoped<IActivityLogService, ActivityLogService>();
builder.Services.AddHostedService<ActivityLogCleanupService>();

// ---- Retention ของ DB หลัก (2026-08-31) - LogEntries/AuthTokens ไม่เคยมี cleanup มาก่อนเลย ----
builder.Services.AddHostedService<MainDbRetentionService>();

// ---- จำกัดการเดารหัสผ่านที่ /api/auth/login (2026-08-31) - singleton เพราะตัวนับต้องอยู่ข้าม request ----
builder.Services.AddSingleton<LoginThrottle>();

// ---- ตรวจ agent secret ของ endpoint ฝั่ง agent ทั้งหมด (2026-08-31) ----
// singleton ได้เพราะไม่ถือ state ใดๆ เอง (อ่าน config + รับ ClientMachine เข้ามาเป็น argument)
builder.Services.AddSingleton<AgentAuthenticator>();

// ---- Program Control (2026-08-31) - จำแนกว่าโปรแกรมที่เจอเป็นเกม/ของไม่เหมาะสมหรือไม่ ----
// OnlineGameLookup เป็น singleton เพราะถือ index ชื่อเกมจาก Steam ไว้ในหน่วยความจำ (หลักแสนรายการ)
// ที่ต้องใช้ร่วมกันทุก request - ถ้าเป็น scoped จะโหลดใหม่ทุกครั้งที่มีเครื่องไหน poll เข้ามา
builder.Services.AddHttpClient();
builder.Services.AddSingleton<ProgramClassifier>();
builder.Services.AddSingleton<OnlineGameLookup>();
builder.Services.AddSingleton<ProgramVerdictService>();

// ---- SignalR: real-time push คู่ขนานกับ HTTP polling เดิม (ไม่แทนที่ poll) ----
// MaximumReceiveMessageSize (WP4-4, แก้ตามคำขอเพิ่ม 3 พ.ย. 2569 หลัง fps test harness เจอจริง) - default
// ของ SignalR คือ 32KB/ข้อความ ซึ่ง "น้อยกว่า" ขนาดเฟรม JPEG ที่ ScreenCaptureService ส่งจริงหลายเฟรม
// (960px กว้าง, quality 45 ได้เฉลี่ย ~20-30KB แต่บางเฟรมที่เนื้อหาซับซ้อน/มีสีเยอะเกิน 32KB ได้) ทำให้
// PushScreenFrame โดน SignalR ปิด connection ทันทีแบบเงียบๆ (เจอจริงตอนรัน fps test harness end-to-end -
// connection หลุดกลางทางโดยไม่มี error message ที่ชี้สาเหตุชัดเจน) ตั้งเพดานใหม่ 256KB ให้เผื่อเหลือเฟือ
// (ไม่กระทบ hub method อื่นที่ไม่เคยส่งข้อมูลใหญ่ขนาดนี้อยู่แล้ว)
builder.Services.AddSignalR(options =>
{
    options.MaximumReceiveMessageSize = 256 * 1024;
});

// ---- เก็บว่า Agent เครื่องไหนเปิด SignalR connection ค้างอยู่ตอนนี้บ้าง (LabHub.RegisterAgent/
// OnDisconnectedAsync เขียน, endpoint ต่างๆ ที่คืน/broadcast ClientMachine อ่าน) - ดู
// AgentConnectionRegistry สำหรับเหตุผลเต็ม ต้องเป็น singleton (state ต้องอยู่ข้ามทุก request/hub
// invocation ไม่ใช่ scoped ตาม request เดียว) ----
builder.Services.AddSingleton<AgentConnectionRegistry>();

// ---- คิวยกมือ (WP4-2, 2026-11-01) - เก็บในหน่วยความจำล้วนๆ ไม่มี migration (ดู RaiseHandQueue) ----
builder.Services.AddSingleton<RaiseHandQueue>();

// ---- แจก/เก็บไฟล์ (WP4-3, 2026-11-01) - อ่านจาก appsettings.json section "FileTransfer" เท่านั้น
// ไม่มี UI แก้ค่านี้ขณะ Server รันอยู่ (ดู Models/FileTransferOptions.cs ว่าทำไม) ----
builder.Services.Configure<FileTransferOptions>(builder.Configuration.GetSection("FileTransfer"));

// ---- "ส่งจอครู" (WP4-4, 2026-11-01) - รีเลย์เฟรมจอครู เก็บแค่ connectionId + เฟรมล่าสุดในหน่วยความจำ
// ล้วนๆ ไม่มี migration เหมือน RaiseHandQueue (ดู ScreenBroadcastRelay) ----
builder.Services.AddSingleton<ScreenBroadcastRelay>();

// ---- Background scan หาเครื่องที่เปลี่ยนสถานะ online/offline (ดู
// ClientOnlineStatusMonitorService) - ชั้นเสริมสำหรับเครื่องที่ไม่เคย connect SignalR เลย ----
builder.Services.AddHostedService<ClientOnlineStatusMonitorService>();

// ---- Background scan หา command ที่ส่งไปแล้วแต่ Agent ไม่เคยรายงานผลจริงกลับมา แล้ว mark
// เป็น TimedOut (ดู CommandResultTimeoutService) - ต้องอยู่ฝั่ง Server เพราะครูอาจปิดหน้า
// report ไปแล้ว แต่ command ที่ค้างยังต้องถูกสรุปผลอยู่ดี ----
builder.Services.AddHostedService<CommandResultTimeoutService>();

// ---- Website Control catalog sync (2026-09-12) - ดึง WebsiteRule จาก list ภายนอกเป็นระยะ
// (ดู WebsiteCatalogSyncer สำหรับ fetch/parse/diff, WebsiteCatalogSyncService สำหรับตัวเดินเวลา
// ทุก 24 ชม.) แยก syncer ออกมาเป็น service ต่างหากเพื่อให้ endpoint "sync-now" เรียกโค้ดเดียวกับ
// timer ได้โดยไม่ต้องพึ่ง BackgroundService ----
builder.Services.AddScoped<WebsiteCatalogSyncer>();
builder.Services.AddHostedService<WebsiteCatalogSyncService>();

// ---- Sign-in ขั้น 3 (WP3-1, 2026-10-31) - สำรอง DB ตาม BackupSettings (ดู Models/BackupSettings.cs) ----
// Scoped เพราะพึ่ง AppDbContext/ActivityLogDbContext ที่เป็น scoped เอง (ต่างจาก singleton อื่นข้างบน)
builder.Services.AddScoped<DatabaseBackupService>();
builder.Services.AddHostedService<DatabaseBackupSchedulerService>();

// ---- รองรับ Windows Service host (ให้ publish เป็น service ได้ทีหลัง) ----
builder.Host.UseWindowsService();

StartupDiagnostics.WriteLine("Host build เสร็จแล้ว");

var app = builder.Build();

// ---- ให้ FileLoggerProvider เริ่มบันทึก Warning ขึ้นไปลง Activity Log ได้ (ต้องรอ app.Build()
// เสร็จก่อนเพราะ provider ถูกสร้างก่อนหน้านั้นมาก - ดู FileLoggerProvider.AttachServiceScopeFactory) ----
fileLoggerProvider.AttachServiceScopeFactory(app.Services.GetRequiredService<IServiceScopeFactory>());

// ---- สร้าง/migrate DB อัตโนมัติตอน start ----
// StartupDiagnostics คร่อม Migrate() ไว้ทั้งสองด้านโดยตั้งใจ: ถ้า log ค้างอยู่ที่บรรทัด
// "กำลัง migrate..." โดยไม่มี "migrate เสร็จแล้ว" ตามมา แปลว่า Migrate() เองค้าง (เช่น SQLite
// file lock ค้างจาก process ก่อนหน้าที่ถูก kill แบบไม่ graceful, หรือ disk-freeze/restore
// software บางตัวไปแทรกแซง OS-level file locking ของ SQLite ทำให้ hang แบบไม่มี exception -
// ยืนยันจาก incident จริงที่เจอ SCM error 1053/7009 (timeout 30 วิ) ตอนรันบนเครื่องที่มี
// freeze software โดยไม่มี Application-log exception ใดๆ เลย
StartupDiagnostics.WriteLine("กำลัง migrate database ทุกไฟล์ (core/website/signin/teaching/activitylog)");
// WAL แยก writer ออกจาก reader (2026-08-31) - ตั้งใน DbModules.MigrateAll ให้ทุกไฟล์
DbModules.MigrateAll(app.Services, StartupDiagnostics.WriteLine);
StartupDiagnostics.WriteLine("Migrate เสร็จแล้ว กำลัง Run()...");

// ---- ตัวกรองโมดูลที่ปิด (M0-1): endpoint ของโมดูลที่ Admin ปิดไว้ตอบ 503 module_disabled ----
app.UseMiddleware<ModuleGateMiddleware>();
app.UseMiddleware<RolePolicyMiddleware>(); // M0-2: ตรวจสิทธิ์ Proctor ตาม allow-list (Endpoints/RolePolicy.cs)

// ---- API Endpoints ----
// แยกตามกลุ่มไว้ใน Endpoints/<Group>Endpoints.cs (WP0, 2026-10-30) - endpoint ใหม่ให้เขียนเป็นไฟล์
// ใหม่ในโฟลเดอร์นั้นแล้วเพิ่มบรรทัด app.MapXxxEndpoints() ตรงนี้บรรทัดเดียว ไม่ต้องแตะไฟล์นี้อีก
app.MapRootEndpoints();
app.MapAuthEndpoints();
app.MapClientEndpoints();
app.MapGlobalStateEndpoints();
app.MapRuleEndpoints();
app.MapWebsiteRuleEndpoints();
app.MapWebsiteCatalogEndpoints();
app.MapPollEndpoints();
app.MapCommandEndpoints(eventCommandLifetime);
app.MapLogEndpoints();
app.MapProgramControlEndpoints();
app.MapTamperReportEndpoints();
app.MapActivityLogEndpoints();
app.MapUserEndpoints();
app.MapRoomEndpoints();
app.MapStaffSessionEndpoints(); // WP2 (2026-10-30) - token แทน bypass/set ที่ไม่มี auth
app.MapSecurityEndpoints(); // WP1 (2026-10-30) - แจก .cer/thumbprint ของ Server เองให้ client
app.MapBrowserHardeningEndpoints(); // WP2-1 (2026-10-31) - ป้องกันการเลี่ยง (browser hardening)
app.MapAllowListPresetEndpoints(); // WP2-2 (2026-10-31) - ชุด Allow-list สำเร็จรูป/กำหนดเองของโหมดสอบ
app.MapWebVisitEndpoints(); // WP2-4 (2026-10-31) - ประวัติเว็บที่ Agent ส่งขึ้นมาทุก 1 นาที

// ---- Sign-in ขั้น 3 (WP3-1, 2026-10-31) ----
app.MapStudentAuthEndpoints(); // login/logout/เปลี่ยนรหัสผ่านของนักเรียน
app.MapStudentSessionEndpoints(); // session ที่เปิดอยู่ + ประวัติการใช้เครื่อง + บังคับ logout
app.MapRosterEndpoints(); // CRUD/นำเข้า CSV/รีเซ็ตรหัส/ปลดล็อก/เลื่อนชั้นของ Roster Manager (WP3-2)
app.MapSignInSettingsEndpoints(); // ตั้งค่า Sign-in + ตั้งค่า/สั่งสำรองข้อมูล DB
app.MapEmergencyCodeEndpoints(); // WP3-4 (2026-10-31) - รหัสฉุกเฉิน TOTP: ตั้งค่า/ทดสอบ/rotate + Agent ส่งประวัติการใช้ขึ้นมา
app.MapLaunchableProgramEndpoints(); // WP4-1 (2026-11-01) - รายการโปรแกรมที่ Admin อนุญาตให้เปิดทั้งห้องได้

// ---- ขั้น 4 เครื่องมือสอน (2026-11-01) ----
app.MapRaiseHandEndpoints(); // WP4-2 - ยกมือขอความช่วยเหลือจากครู
app.MapFileTransferEndpoints(); // WP4-3 - แจก/เก็บไฟล์
app.MapFileJobsEndpoints(); // P1-C - รายการงานเก็บ/ประวัติแจก สำหรับหน้าแจก/เก็บไฟล์
app.MapLockStateEndpoints(); // P1-C - แถบ "ล็อกอยู่ N เครื่อง" บนหน้าแรก

// ---- Core + โมดูล (M0-1, 2026-11-10) ----
app.MapModuleEndpoints(); // รายการโมดูล + สวิตช์เปิด/ปิด
app.MapModuleAdminEndpoints(); // M0-3: รายละเอียดโมดูล + ลบข้อมูลโมดูล + ค่าตั้งเมนูต่อบัญชี
app.MapExamEndpoints(); // M1-1: โมดูล Exam (Exam/ExamModule.cs)
app.MapBackupRestoreEndpoints(); // กู้คืนฐานข้อมูลทั้งชุด

app.Run();
