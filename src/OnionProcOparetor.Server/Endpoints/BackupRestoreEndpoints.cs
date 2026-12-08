using OnionProcOparetor.Server.Data;
using OnionProcOparetor.Server.Services;
using static OnionProcOparetor.Server.Endpoints.AuthHelpers;

namespace OnionProcOparetor.Server.Endpoints;

record RestoreBackupRequest(string Timestamp);

/// <summary>
/// กู้คืนฐานข้อมูลทั้งชุด (M0-1, 2026-11-10) - Admin เท่านั้น
/// GET  /api/settings/backup/sets     - รายการชุดสำรองที่เลือกกู้คืนได้ (timestamp, ไฟล์ในชุด, ขนาด)
/// POST /api/settings/backup/restore  - body { timestamp } กู้คืนทุกไฟล์ในชุดนั้นพร้อมกัน
///   (สำรองสถานะปัจจุบันเป็นชุดใหม่ให้ก่อนเสมอ) หลังกู้ core.db ผู้ใช้/token กลับเป็นของตอนสำรอง ต้องล็อกอินใหม่
/// </summary>
public static class BackupRestoreEndpoints
{
    public static WebApplication MapBackupRestoreEndpoints(this WebApplication app)
    {
        app.MapGet("/api/settings/backup/sets", async (HttpRequest request, CoreDbContext db, DatabaseBackupService backupService) =>
        {
            var admin = await GetAuthorizedAdmin(request, db);
            if (admin is null) return Results.Unauthorized();
            if (admin.HasDefaultPassword) return Results.Json(new { error = "Password change required before continuing." }, statusCode: 403);
            if (RequireAdmin(admin) is { } forbidden) return forbidden;

            var sets = await backupService.ListBackupSetsAsync();
            return Results.Ok(sets.Select(s => new { s.Timestamp, s.FileNames, s.SizeBytes, s.CreatedAtUtc }));
        });

        app.MapPost("/api/settings/backup/restore", async (RestoreBackupRequest req, HttpRequest request, CoreDbContext db,
            DatabaseBackupService backupService, IActivityLogService activityLog) =>
        {
            var admin = await GetAuthorizedAdmin(request, db);
            if (admin is null) return Results.Unauthorized();
            if (admin.HasDefaultPassword) return Results.Json(new { error = "Password change required before continuing." }, statusCode: 403);
            if (RequireAdmin(admin) is { } forbidden) return forbidden;

            try
            {
                var result = await backupService.RestoreAsync(req.Timestamp ?? string.Empty);

                // บันทึกหลังกู้คืนเสร็จ (activitylog.db อาจถูกกู้คืนด้วย - บันทึกลงไฟล์ใหม่ที่กู้แล้ว)
                await activityLog.LogAdminActionAsync(admin, "DatabaseRestored",
                    $"{admin.Username} กู้คืนฐานข้อมูลจากชุด {result.Timestamp} (สำรองก่อนกู้ไว้ที่ชุด {result.PreRestoreBackupTimestamp})");

                return Results.Ok(new { result.Timestamp, result.RestoredKeys, result.SkippedKeys, result.PreRestoreBackupTimestamp });
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
            catch (FileNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        return app;
    }
}
