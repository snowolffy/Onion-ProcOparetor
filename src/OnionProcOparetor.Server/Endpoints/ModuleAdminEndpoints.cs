using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using OnionProcOparetor.Server.Data;
using OnionProcOparetor.Server.Models;
using OnionProcOparetor.Server.Services;
using static OnionProcOparetor.Server.Endpoints.AuthHelpers;

namespace OnionProcOparetor.Server.Endpoints;

record PurgeModuleDataRequest(string? ConfirmName);
record SetUiPrefsRequest(List<string>? CollapsedGroups);

/// <summary>
/// ส่วนที่ M0-3 (2026-11-10) เพิ่มให้เมนูของ Console/OnlineConsole - แยกจาก ModuleEndpoints (M0-1) เพื่อไม่ชนกัน
///
/// GET  /api/modules/details              - Admin · ไฟล์ DB ของแต่ละโมดูล + ขนาด (หน้า ตั้งค่า › โมดูล)
/// POST /api/modules/{key}/purge-data     - Admin · ลบข้อมูลของโมดูลที่ "ปิดอยู่" เท่านั้น (สำรองทั้งชุดก่อน)
/// GET  /api/admin/ui-prefs               - ทุกบทบาท · กลุ่มเมนูที่พับไว้ของบัญชีตัวเอง
/// PUT  /api/admin/ui-prefs               - ทุกบทบาท · บันทึกกลุ่มที่พับไว้ (เก็บที่ Server เพราะเครื่องครูอาจถูก freeze)
/// </summary>
public static class ModuleAdminEndpoints
{
    // รหัสกลุ่มเมนูที่ยอมเก็บ - กันขยะ/ข้อมูลยาวผิดปกติ (รหัสจริงเป็นตัวพิมพ์เล็กสั้นๆ เช่น "web", "classroom")
    private static readonly Regex GroupIdPattern = new("^[a-z0-9_-]{1,32}$", RegexOptions.Compiled);

    public static WebApplication MapModuleAdminEndpoints(this WebApplication app)
    {
        app.MapGet("/api/modules/details", async (HttpRequest request, CoreDbContext db, ModuleService modules,
            IConfiguration config) =>
        {
            var admin = await GetAuthorizedAdmin(request, db);
            if (admin is null) return Results.Unauthorized();
            if (RequireAdmin(admin) is { } forbidden) return forbidden;

            var enabled = await modules.GetEnabledKeysAsync();
            return Results.Ok(AppModules.All.Select(m =>
            {
                var dbModule = DbModules.All.FirstOrDefault(d => d.Key == m.Key);
                string? path = dbModule is null ? null : DbModules.GetDataSourcePath(config, dbModule);
                return new
                {
                    key = m.Key,
                    name = m.DisplayName,
                    enabled = enabled.Contains(m.Key),
                    dbFile = dbModule?.FileName,
                    sizeBytes = path is not null && File.Exists(path) ? new FileInfo(path).Length : 0L
                };
            }));
        });

        // ลบข้อมูลของโมดูลที่ปิดอยู่ ----------------------------------------------------------------
        // วิธีที่เลือก: "drop แล้วสร้างไฟล์ใหม่ผ่าน migration" (EnsureDeleted + Migrate) ไม่ใช่ DELETE ทีละตาราง
        // เหตุผล: ตารางที่มี seed (HasData เช่น SignInSettings, BrowserHardeningSettings, ชุด Allow-list) ต้องกลับมาเป็น
        // ค่าตั้งต้นครบเหมือน DB ใหม่เอี่ยม ถ้าลบแถวทิ้งแล้วโค้ดที่สมมติว่ามีแถว Id=1 จะพัง · และไม่ต้องไล่รายชื่อตาราง
        // ความปลอดภัย: (1) ต้องปิดโมดูลก่อน (ตัวกรอง endpoint ตอบ 503 อยู่แล้ว จึงไม่มีคำขอใหม่เข้ามาเขียนไฟล์นี้)
        // (2) สำรองทั้งชุดก่อนทุกครั้ง ถ้าสำรองไม่สำเร็จจะไม่ลบอะไร (3) ต้องพิมพ์ชื่อโมดูลยืนยัน
        // ไม่แตะโมดูลอื่นและ core.db · ไฟล์บนดิสก์ที่โมดูลสร้าง (เช่นไฟล์ที่แจกให้นักเรียน) ไม่ถูกลบ
        app.MapPost("/api/modules/{key}/purge-data", async (string key, PurgeModuleDataRequest req, HttpRequest request,
            HttpContext http, CoreDbContext db, ModuleService modules, DatabaseBackupService backup,
            IConfiguration config, IActivityLogService activityLog, ILogger<ModuleService> logger) =>
        {
            var admin = await GetAuthorizedAdmin(request, db);
            if (admin is null) return Results.Unauthorized();
            if (admin.HasDefaultPassword) return Results.Json(new { error = "Password change required before continuing." }, statusCode: 403);
            if (RequireAdmin(admin) is { } forbidden) return forbidden;

            var module = AppModules.Find(key);
            var dbModule = module is null ? null : DbModules.All.FirstOrDefault(d => d.Key == module.Key);
            if (module is null || dbModule is null)
            {
                return Results.NotFound(new { error = "ไม่รู้จักโมดูลนี้ หรือโมดูลนี้ไม่มีฐานข้อมูล" });
            }

            if (await modules.IsEnabledAsync(module.Key))
            {
                return Results.Json(new { error = "module_enabled", message = "ลบข้อมูลได้เฉพาะโมดูลที่ปิดอยู่ ปิดโมดูลก่อน" },
                    statusCode: StatusCodes.Status409Conflict);
            }

            var typed = (req.ConfirmName ?? string.Empty).Trim();
            if (!typed.Equals(module.DisplayName, StringComparison.OrdinalIgnoreCase)
                && !typed.Equals(module.Key, StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new { error = "confirm_mismatch", message = $"ต้องพิมพ์ชื่อโมดูล \"{module.DisplayName}\" ให้ตรงเพื่อยืนยัน" });
            }

            // 1) สำรองทั้งชุดก่อน - ถ้าพลาดจะ throw ออกไปก่อนถึงขั้นลบ (ไม่มีอะไรเสียหาย)
            DatabaseBackupService.BackupResult backupResult;
            try
            {
                backupResult = await backup.BackupNowAsync();
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "ลบข้อมูลโมดูล {Module} ยกเลิก: สำรองข้อมูลไม่สำเร็จ", module.Key);
                return Results.Json(new { error = "backup_failed", message = "สำรองข้อมูลก่อนลบไม่สำเร็จ จึงยังไม่ลบอะไร: " + ex.Message },
                    statusCode: StatusCodes.Status500InternalServerError);
            }

            // 2) drop ไฟล์ แล้ว migrate สร้างใหม่ (ได้ seed ครบ)
            try
            {
                var ctx = DbModules.GetContext(http.RequestServices, dbModule);
                await ctx.Database.EnsureDeletedAsync();
                await ctx.Database.MigrateAsync();
                try { await ctx.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;"); }
                catch { /* ไม่จำเป็น - เหมือนตอน startup */ }
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "ลบข้อมูลโมดูล {Module} ไม่สำเร็จ (มีชุดสำรองก่อนลบ {Dir})", module.Key, backupResult.Directory);
                return Results.Json(new
                {
                    error = "purge_failed",
                    message = $"ลบข้อมูลไม่สำเร็จ: {ex.Message} (ชุดสำรองก่อนลบอยู่ที่ {backupResult.Directory})"
                }, statusCode: StatusCodes.Status500InternalServerError);
            }

            await activityLog.LogAdminActionAsync(admin, "ModuleDataPurged",
                $"{admin.Username} ลบข้อมูลของโมดูล {module.DisplayName} (สำรองก่อนลบที่ {backupResult.Directory})");

            return Results.Ok(new
            {
                key = module.Key,
                name = module.DisplayName,
                backupDirectory = backupResult.Directory,
                backupFiles = backupResult.FileNames
            });
        });

        // ค่าตั้งเมนูต่อบัญชี ---------------------------------------------------------------------
        app.MapGet("/api/admin/ui-prefs", async (HttpRequest request, CoreDbContext db) =>
        {
            var admin = await GetAuthorizedAdmin(request, db);
            if (admin is null) return Results.Unauthorized();

            var pref = await db.AdminUiPrefs.AsNoTracking().FirstOrDefaultAsync(p => p.AdminUserId == admin.Id);
            return Results.Ok(new { collapsedGroups = ParseGroups(pref?.CollapsedGroupsJson) });
        });

        app.MapPut("/api/admin/ui-prefs", async (SetUiPrefsRequest req, HttpRequest request, CoreDbContext db) =>
        {
            var admin = await GetAuthorizedAdmin(request, db);
            if (admin is null) return Results.Unauthorized();

            var groups = (req.CollapsedGroups ?? new List<string>())
                .Where(g => g is not null && GroupIdPattern.IsMatch(g))
                .Distinct()
                .Take(32)
                .ToList();

            var pref = await db.AdminUiPrefs.FirstOrDefaultAsync(p => p.AdminUserId == admin.Id);
            if (pref is null)
            {
                pref = new AdminUiPref { AdminUserId = admin.Id };
                db.AdminUiPrefs.Add(pref);
            }
            pref.CollapsedGroupsJson = JsonSerializer.Serialize(groups);
            pref.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();

            return Results.Ok(new { collapsedGroups = groups });
        });

        return app;
    }

    private static List<string> ParseGroups(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new List<string>();
        try
        {
            return JsonSerializer.Deserialize<List<string>>(json) ?? new List<string>();
        }
        catch (JsonException)
        {
            return new List<string>();
        }
    }
}
