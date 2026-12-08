using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OnionProcOparetor.Server.Data;
using OnionProcOparetor.Server.Models;

namespace OnionProcOparetor.Server.Services;

/// <summary>
/// สำรอง/กู้คืนข้อมูล DB ทุกไฟล์ตามตั้งค่า BackupSettings (WP3-1, 2026-10-31; M0-1, 2026-11-10 วนตาม
/// registry <see cref="DbModules"/> แทนการเขียนตายตัว 2 ไฟล์) - ดู wireframe nf-settings-more.dc.html หัวข้อ "สำรองข้อมูล"
///
/// ชุดสำรอง 1 ชุด = ไฟล์ {key}-{timestamp}.db ของทุกโมดูล (core-X.db, website-X.db, signin-X.db, teaching-X.db,
/// activitylog-X.db) ใช้ timestamp เดียวกันจับคู่เป็นชุด
///
/// ใช้ `VACUUM INTO` ของ SQLite แทนการ copy ไฟล์ตรงๆ เพราะ Server รันอยู่ตลอดเวลาขณะทำสำรอง (40 เครื่อง poll เข้ามา
/// + journal_mode=WAL) การ copy .db เฉยๆ ขณะมี writer ได้ snapshot ไม่ครบ `VACUUM INTO` เขียน snapshot ที่
/// consistent เสมอ
///
/// กู้คืน (RestoreAsync) ใช้ SQLite online backup API ของ Microsoft.Data.Sqlite เขียนทับไฟล์ที่กำลังใช้งานอยู่
/// โดยไม่ต้องหยุด service
///
/// เรียกใช้จาก:
///   - Endpoints/SignInSettingsEndpoints.cs (ปุ่ม "สำรองตอนนี้"), Endpoints/BackupRestoreEndpoints.cs (กู้คืน)
///   - Services/DatabaseBackupSchedulerService.cs (ตัวเดินเวลา)
///   - Endpoints/RosterEndpoints.cs (ก่อนเลื่อนชั้นปีการศึกษาเสมอ)
/// </summary>
public class DatabaseBackupService
{
    private static readonly Regex TimestampPattern = new(@"^\d{8}-\d{6}$", RegexOptions.Compiled);

    private readonly CoreDbContext _db;
    private readonly IServiceProvider _services;
    private readonly IConfiguration _config;
    private readonly ModuleService _modules;
    private readonly ILogger<DatabaseBackupService> _logger;

    public DatabaseBackupService(CoreDbContext db, IServiceProvider services, IConfiguration config,
        ModuleService modules, ILogger<DatabaseBackupService> logger)
    {
        _db = db;
        _services = services;
        _config = config;
        _modules = modules;
        _logger = logger;
    }

    /// <summary>โฟลเดอร์ default เมื่อ BackupSettings.StoragePath ว่าง/ไม่ได้ตั้ง</summary>
    public static string DefaultBackupDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "OnionProcOparetor", "backups");

    /// <summary>
    /// ชุดสำรองที่ถูกสร้างในรอบนี้ - MainFileName = ไฟล์ core, ActivityLogFileName = ไฟล์ activity log (คง field เดิมไว้
    /// ให้ Console เก่าไม่พัง) ส่วน FileNames คือทุกไฟล์ในชุด
    /// </summary>
    public record BackupResult(string MainFileName, string ActivityLogFileName, IReadOnlyList<string> FileNames,
        string Directory, long TotalSizeBytes, DateTime CreatedAtUtc);

    /// <summary>ชุดสำรองหนึ่งชุดที่มีอยู่ในโฟลเดอร์</summary>
    public record BackupSet(string Timestamp, IReadOnlyList<string> FileNames, long SizeBytes, DateTime CreatedAtUtc);

    public record RestoreResult(string Timestamp, IReadOnlyList<string> RestoredKeys, IReadOnlyList<string> SkippedKeys,
        string PreRestoreBackupTimestamp);

    private async Task<string> GetDirectoryAsync()
    {
        var settings = await GetOrCreateSettingsAsync();
        return string.IsNullOrWhiteSpace(settings.StoragePath) ? DefaultBackupDirectory : settings.StoragePath;
    }

    /// <summary>สำรองทันที - ใช้ timestamp เดียวกันตั้งชื่อทุกไฟล์ อัปเดต LastBackup* แล้วล้างชุดเก่าเกิน RetentionCount</summary>
    public async Task<BackupResult> BackupNowAsync()
    {
        var settings = await GetOrCreateSettingsAsync();
        var dir = string.IsNullOrWhiteSpace(settings.StoragePath) ? DefaultBackupDirectory : settings.StoragePath;
        Directory.CreateDirectory(dir);

        // timestamp ชนกับชุดที่มีอยู่ (เช่น สำรองก่อน restore ตรงวินาทีเดียวกับชุดก่อนหน้า) -> ขยับไปวินาทีถัดไปจนว่าง
        // คงรูปแบบ yyyyMMdd-HHmmss เดิมไว้ ไม่ต้องแก้การจัดรายการ/ลบชุดเก่า (ชุดใหม่ยังเรียงใหม่สุดเสมอ)
        var stamp = DateTime.UtcNow;
        while (DbModules.All.Any(m => File.Exists(Path.Combine(dir, $"{m.Key}-{stamp:yyyyMMdd-HHmmss}.db"))))
        {
            stamp = stamp.AddSeconds(1);
        }
        var timestamp = stamp.ToString("yyyyMMdd-HHmmss");
        var fileNames = new List<string>();
        long totalSize = 0;

        foreach (var module in DbModules.All)
        {
            var fileName = $"{module.Key}-{timestamp}.db";
            var fullPath = Path.Combine(dir, fileName);
            var ctx = DbModules.GetContext(_services, module);

            // ExecuteSqlInterpolated parameterize path ให้เอง (กัน SQL injection)
            await ctx.Database.ExecuteSqlInterpolatedAsync($"VACUUM INTO {fullPath}");

            fileNames.Add(fileName);
            totalSize += new FileInfo(fullPath).Length;
        }

        var mainFileName = fileNames[0];
        var activityLogFileName = fileNames.First(f => f.StartsWith("activitylog-"));

        settings.LastBackupAt = DateTime.UtcNow;
        settings.LastBackupFileName = mainFileName;
        settings.LastBackupSizeBytes = totalSize;
        settings.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        _logger.LogInformation("Database backup created: {Files} ({SizeBytes} bytes) in {Dir}",
            string.Join(" + ", fileNames), totalSize, dir);

        CleanupOldBackups(dir, settings.RetentionCount);

        return new BackupResult(mainFileName, activityLogFileName, fileNames, dir, totalSize, DateTime.UtcNow);
    }

    /// <summary>
    /// ลบชุดสำรองเก่าที่เกินจำนวนชุด (RetentionCount) - จัดกลุ่มเป็นชุดด้วย timestamp เรียงใหม่ไปเก่า
    /// ไม่ throw ถ้ามีไฟล์แปลกปลอมปน (ข้ามเฉยๆ)
    /// </summary>
    private void CleanupOldBackups(string dir, int retentionCount)
    {
        if (retentionCount <= 0) return; // 0 หรือติดลบ = ไม่ลบอะไรเลย

        try
        {
            foreach (var oldTimestamp in FindTimestamps(dir).Skip(retentionCount))
            {
                foreach (var module in DbModules.All)
                {
                    var path = Path.Combine(dir, $"{module.Key}-{oldTimestamp}.db");
                    if (File.Exists(path))
                    {
                        File.Delete(path);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            // ไม่ hard-fail การสำรองเพราะลบไฟล์เก่าไม่สำเร็จ - ไฟล์ใหม่ที่สร้างเสร็จแล้วสำคัญกว่า
            _logger.LogWarning(ex, "ลบไฟล์สำรองเก่าไม่สำเร็จ (ไม่กระทบไฟล์สำรองใหม่ที่สร้างเสร็จแล้ว)");
        }
    }

    /// <summary>timestamp ของทุกชุดในโฟลเดอร์ (ใหม่ไปเก่า) - นับจากไฟล์ core เป็นหลัก</summary>
    private static List<string> FindTimestamps(string dir)
    {
        var prefix = DbModules.Core.Key + "-";
        return Directory.GetFiles(dir, prefix + "*.db")
            .Select(f => Path.GetFileNameWithoutExtension(f)[prefix.Length..])
            .Where(t => TimestampPattern.IsMatch(t))
            .OrderByDescending(t => t, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>รายการชุดสำรองที่มีอยู่ตอนนี้ในโฟลเดอร์ปัจจุบัน (ใหม่ไปเก่า)</summary>
    public async Task<List<BackupSet>> ListBackupSetsAsync()
    {
        var dir = await GetDirectoryAsync();
        if (!Directory.Exists(dir))
        {
            return new List<BackupSet>();
        }

        var sets = new List<BackupSet>();
        foreach (var timestamp in FindTimestamps(dir))
        {
            var files = DbModules.All
                .Select(m => new FileInfo(Path.Combine(dir, $"{m.Key}-{timestamp}.db")))
                .Where(f => f.Exists)
                .ToList();
            sets.Add(new BackupSet(timestamp, files.Select(f => f.Name).ToList(),
                files.Sum(f => f.Length), files[0].CreationTimeUtc));
        }
        return sets;
    }

    /// <summary>รูปแบบเดิมที่ GET /api/settings/backup ใช้ (FileName = ไฟล์ core, Size = ทั้งชุด)</summary>
    public async Task<List<(string FileName, long SizeBytes, DateTime CreatedAtUtc)>> ListBackupsAsync()
    {
        var sets = await ListBackupSetsAsync();
        return sets.Select(s => (s.FileNames[0], s.SizeBytes, s.CreatedAtUtc)).ToList();
    }

    /// <summary>
    /// กู้คืนทั้งชุดตาม timestamp (M0-1) - ก่อนเขียนทับ สำรองสถานะปัจจุบันเป็นอีกชุดหนึ่งเสมอ (undo ได้)
    /// ไฟล์ที่ไม่มีในชุด (เช่นชุดเก่าก่อนมีโมดูลนั้น) จะถูกข้ามและรายงานใน SkippedKeys
    /// หลังกู้คืนรัน Migrate() ซ้ำเผื่อชุดสำรองมี schema เก่ากว่า
    /// ข้อควรรู้: core.db ถูกเขียนทับด้วย ผู้ใช้/token จึงเป็นของตอนสำรอง ต้องล็อกอินใหม่
    /// </summary>
    public async Task<RestoreResult> RestoreAsync(string timestamp)
    {
        if (!TimestampPattern.IsMatch(timestamp))
        {
            throw new ArgumentException("รูปแบบ timestamp ไม่ถูกต้อง (ต้องเป็น yyyyMMdd-HHmmss)");
        }

        var dir = await GetDirectoryAsync();
        var corePath = Path.Combine(dir, $"{DbModules.Core.Key}-{timestamp}.db");
        if (!File.Exists(corePath))
        {
            throw new FileNotFoundException("ไม่พบชุดสำรองนี้");
        }

        // ตรวจทุกไฟล์ในชุดก่อนแตะข้อมูลจริง - ไฟล์เสียแม้ไฟล์เดียวต้องไม่เริ่มกู้คืนเลย
        var toRestore = new List<(DbModule Module, string Path)>();
        var skipped = new List<string>();
        foreach (var module in DbModules.All)
        {
            var path = Path.Combine(dir, $"{module.Key}-{timestamp}.db");
            if (!File.Exists(path)) { skipped.Add(module.Key); continue; }

            using var check = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false
            }.ToString());
            check.Open();
            using var cmd = check.CreateCommand();
            cmd.CommandText = "PRAGMA quick_check;";
            var result = (string?)cmd.ExecuteScalar();
            if (result != "ok")
            {
                throw new InvalidOperationException($"ไฟล์สำรอง {Path.GetFileName(path)} เสียหาย ({result}) - ไม่ได้กู้คืนอะไรเลย");
            }
            toRestore.Add((module, path));
        }

        // สำรองสถานะปัจจุบันไว้ก่อน (ถ้า restore ผิดชุด ย้อนกลับได้)
        var pre = await BackupNowAsync();
        var preTimestamp = pre.MainFileName[(DbModules.Core.Key.Length + 1)..^3];

        foreach (var (module, path) in toRestore)
        {
            var destCs = new SqliteConnectionStringBuilder(DbModules.GetConnectionString(_config, module))
            {
                Pooling = false,
                DefaultTimeout = 30
            }.ToString();

            using (var source = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false
            }.ToString()))
            using (var destination = new SqliteConnection(destCs))
            {
                source.Open();
                destination.Open();
                source.BackupDatabase(destination);
            }

            // ปรับ schema ให้ทันโค้ดปัจจุบัน (ชุดสำรองเก่ากว่าอาจขาด migration ล่าสุด)
            var ctx = DbModules.GetContext(_services, module);
            ctx.ChangeTracker.Clear();
            await ctx.Database.MigrateAsync();
        }

        SqliteConnection.ClearAllPools();
        _modules.Invalidate();

        _logger.LogWarning("กู้คืนฐานข้อมูลจากชุด {Timestamp}: {Keys} (สำรองก่อนกู้ไว้ที่ชุด {Pre})",
            timestamp, string.Join(",", toRestore.Select(t => t.Module.Key)), preTimestamp);

        return new RestoreResult(timestamp, toRestore.Select(t => t.Module.Key).ToList(), skipped, preTimestamp);
    }

    /// <summary>
    /// BackupSettings มี seed row Id=1 เสมอตอน migrate (ดู CoreDbContext) แต่ยังกันพลาดไว้เผื่อแถวถูกลบด้วยมือ
    /// </summary>
    public async Task<BackupSettings> GetOrCreateSettingsAsync()
    {
        var settings = await _db.BackupSettings.FirstOrDefaultAsync(s => s.Id == 1);
        if (settings is null)
        {
            settings = new BackupSettings { Id = 1 };
            _db.BackupSettings.Add(settings);
            await _db.SaveChangesAsync();
        }
        return settings;
    }
}
