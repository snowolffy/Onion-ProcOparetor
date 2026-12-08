using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace OnionProcOparetor.Server.Data;

/// <summary>
/// ไฟล์ DB หนึ่งไฟล์ในระบบ (M0-1, 2026-11-10) - registry ตัวเดียวที่ startup migrate, backup, retention,
/// restore และ seed DB ทดสอบวนตามรายการนี้ ห้าม hardcode รายชื่อไฟล์ที่อื่น
/// </summary>
/// <param name="Key">รหัสสั้น ใช้เป็นคำนำหน้าไฟล์สำรอง (core-20261110-120000.db)</param>
/// <param name="ConnectionName">ชื่อใน ConnectionStrings (ตั้งทับได้ด้วย env ConnectionStrings__XxxConnection)</param>
/// <param name="FileName">ชื่อไฟล์ default ใต้ %ProgramData%\OnionProcOparetor\</param>
/// <param name="ContextType">DbContext ของไฟล์นี้</param>
/// <param name="Register">ลงทะเบียน DbContext เข้า DI</param>
public sealed record DbModule(
    string Key,
    string ConnectionName,
    string FileName,
    Type ContextType,
    Action<IServiceCollection, Action<DbContextOptionsBuilder>> Register);

public static class DbModules
{
    public static readonly IReadOnlyList<DbModule> All = new List<DbModule>
    {
        new("core", "CoreConnection", "core.db", typeof(CoreDbContext),
            (s, o) => s.AddDbContext<CoreDbContext>(o)),
        new("website", "WebsiteConnection", "website.db", typeof(WebsiteDbContext),
            (s, o) => s.AddDbContext<WebsiteDbContext>(o)),
        new("signin", "SignInConnection", "signin.db", typeof(SignInDbContext),
            (s, o) => s.AddDbContext<SignInDbContext>(o)),
        new("teaching", "TeachingConnection", "teaching.db", typeof(TeachingDbContext),
            (s, o) => s.AddDbContext<TeachingDbContext>(o)),
        new("activitylog", "ActivityLogConnection", "activitylog.db", typeof(ActivityLogDbContext),
            (s, o) => s.AddDbContext<ActivityLogDbContext>(o)),
        new("exam", "ExamConnection", "exam.db", typeof(ExamDbContext),
            (s, o) => s.AddDbContext<ExamDbContext>(o)),
    };

    public static DbModule Core => All[0];

    public static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "OnionProcOparetor");

    /// <summary>connection string ดิบของไฟล์นี้ (จาก config ถ้ามี ไม่งั้น default ใต้ ProgramData)</summary>
    public static string GetConnectionString(IConfiguration config, DbModule module) =>
        config.GetConnectionString(module.ConnectionName)
        ?? $"Data Source={Path.Combine(DefaultDirectory, module.FileName)}";

    /// <summary>path ไฟล์จริง (Data Source) ของไฟล์นี้</summary>
    public static string GetDataSourcePath(IConfiguration config, DbModule module) =>
        new SqliteConnectionStringBuilder(GetConnectionString(config, module)).DataSource;

    /// <summary>
    /// ปรับ connection string ให้ทนการเขียนพร้อมกัน (2026-08-31) - ย้ายมาจาก Program.cs ไม่เปลี่ยนพฤติกรรม
    /// ภาระจริง: 40 Agent poll + Console อ่านทุกไม่กี่วินาที + BackgroundService หลายตัวเขียนพร้อมกัน
    /// busy timeout 0 ของ default = "database is locked" ทันที จึงตั้งให้รอแทน
    /// </summary>
    public static string WithConcurrencySettings(string raw)
    {
        var csb = new SqliteConnectionStringBuilder(raw)
        {
            DefaultTimeout = 30,
            Pooling = true
        };
        return csb.ToString();
    }

    /// <summary>สร้างโฟลเดอร์ของทุกไฟล์ + ลงทะเบียนทุก DbContext</summary>
    public static void AddAll(IServiceCollection services, IConfiguration config)
    {
        foreach (var module in All)
        {
            var raw = GetConnectionString(config, module);
            var dir = Path.GetDirectoryName(new SqliteConnectionStringBuilder(raw).DataSource);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var withSettings = WithConcurrencySettings(raw);
            module.Register(services, o => o.UseSqlite(withSettings));
        }
    }

    /// <summary>ดึง DbContext ของไฟล์นี้จาก scope ปัจจุบัน</summary>
    public static DbContext GetContext(IServiceProvider scopedServices, DbModule module) =>
        (DbContext)scopedServices.GetRequiredService(module.ContextType);

    /// <summary>
    /// migrate ทุกไฟล์ + เปิด WAL (ย้ายมาจาก Program.cs) - WAL แยก writer ออกจาก reader เหมาะกับโหลดของระบบนี้
    /// (ข้อควรรู้: WAL สร้างไฟล์คู่ -wal/-shm ข้างไฟล์ .db การก๊อปไฟล์ .db ตรงๆ ขณะรันได้ข้อมูลไม่ครบ ใช้ backup service)
    /// </summary>
    public static void MigrateAll(IServiceProvider services, Action<string> log)
    {
        using var scope = services.CreateScope();
        foreach (var module in All)
        {
            log($"กำลัง migrate {module.Key} ({module.ContextType.Name})");
            var ctx = GetContext(scope.ServiceProvider, module);
            ctx.Database.Migrate();
            try
            {
                ctx.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");
            }
            catch (Exception ex)
            {
                // ไม่ hard-fail: WAL เป็นการ "ทำให้ดีขึ้น" ไม่ใช่เงื่อนไขจำเป็น
                log($"ตั้ง journal_mode=WAL ของ {module.Key} ไม่สำเร็จ (รันต่อด้วย mode เดิม): {ex.Message}");
            }
        }
    }
}

/// <summary>
/// โมดูลที่ Admin เปิด/ปิดได้ (M0-1) - สวิตช์เก็บใน core.db (ModuleSwitch) ค่าเริ่มต้นเปิดทุกตัว
/// PathPrefixes = endpoint ของโมดูลนี้ ถ้าปิดอยู่จะตอบ 503 { error: "module_disabled" } (ดู ModuleGateMiddleware)
/// Core และ Activity Log ไม่อยู่ในรายการ (ปิดไม่ได้)
/// </summary>
public sealed record AppModule(string Key, string DisplayName, string[] PathPrefixes);

public static class AppModules
{
    public static readonly IReadOnlyList<AppModule> All = new List<AppModule>
    {
        new("website", "Website Control", new[]
        {
            "/api/website-rules", "/api/website-catalog-sources", "/api/browser-hardening",
            "/api/allowlist-presets", "/api/web-visits"
        }),
        new("signin", "Sign-in นักเรียน", new[] { "/api/students", "/api/settings/signin" }),
        new("teaching", "เครื่องมือสอน", new[] { "/api/launchable-programs", "/api/files", "/api/raisehand" }),
        // M1-4: ลบโหมดสอบเดิม (/api/exam-sessions) แล้ว ·
        // คำสั่งจบ/เอาเครื่องออก อยู่ที่ "/api/exam-control" นอก prefix นี้ เพื่อให้ผ่านเสมอแม้โมดูลปิด
        new("exam", "ระบบสอบ", new[] { "/api/exam" }),
    };

    public static AppModule? Find(string key) =>
        All.FirstOrDefault(m => string.Equals(m.Key, key, StringComparison.OrdinalIgnoreCase));

    /// <summary>หาโมดูลที่เป็นเจ้าของ path นี้ (null = path ของ core หรือไม่ใช่ของโมดูลไหน)</summary>
    public static AppModule? FindByPath(PathString path)
    {
        var value = path.Value ?? string.Empty;
        foreach (var module in All)
        {
            foreach (var prefix in module.PathPrefixes)
            {
                if (value.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
                    value.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase))
                {
                    return module;
                }
            }
        }
        return null;
    }
}
