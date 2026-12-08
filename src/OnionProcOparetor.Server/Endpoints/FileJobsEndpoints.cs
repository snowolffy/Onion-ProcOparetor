using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OnionProcOparetor.Server.Data;
using OnionProcOparetor.Server.Models;
using OnionProcOparetor.Server.Services;
using static OnionProcOparetor.Server.Endpoints.AuthHelpers;

namespace OnionProcOparetor.Server.Endpoints;

/// <summary>
/// หน้า "แจก/เก็บไฟล์" ของ Console (P1-C, 2026-11-11) - endpoint ฝั่งอ่านที่หน้าเมนูต้องใช้
/// (รายการงานเก็บ, ดาวน์โหลดไฟล์รายเครื่อง, ประวัติการแจก) · งานเก็บอยู่ที่ Server (teaching.db) ปิด Console แล้วไม่หาย
/// ไม่มีตารางใหม่ - ใช้ FileCollectionJobs/CollectedFiles/DistributedFiles เดิม
/// Proctor เข้าไม่ได้: /api/files ไม่อยู่ในรายการของ RolePolicy.ProctorRoutes (middleware ตอบ 403) และ
/// ถูกกรองตามสวิตช์โมดูล "teaching" ด้วย path prefix ใน DbModules
/// </summary>
public static class FileJobsEndpoints
{
    public static WebApplication MapFileJobsEndpoints(this WebApplication app)
    {
        // รายการงานเก็บทั้งหมด (ใหม่สุดก่อน) พร้อมจำนวนที่ส่งแล้ว/เป้าหมาย
        app.MapGet("/api/files/collection-jobs", async (HttpRequest request, TeachingDbContext db, CoreDbContext coreDb, IOptions<FileTransferOptions> options) =>
        {
            var admin = await GetAuthorizedAdmin(request, coreDb);
            if (admin is null)
                return Results.Unauthorized();

            var jobs = await db.FileCollectionJobs.OrderByDescending(j => j.CreatedAt).Take(100).ToListAsync();
            var jobIds = jobs.Select(j => j.Id).ToList();
            var collectedCounts = await db.CollectedFiles
                .Where(f => jobIds.Contains(f.JobId))
                .GroupBy(f => f.JobId)
                .Select(g => new { JobId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.JobId, x => x.Count);

            var allCount = await coreDb.ClientMachines.CountAsync();
            var roomCounts = await coreDb.ClientMachines.Where(c => c.RoomId != null)
                .GroupBy(c => c.RoomId).Select(g => new { RoomId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.RoomId!.Value, x => x.Count);

            return Results.Ok(jobs.Select(j => new
            {
                j.Id,
                j.Name,
                j.FileNamePattern,
                j.ClosesAt,
                j.CreatedAt,
                j.CreatedByUsername,
                isOpen = j.IsOpen,
                collectedCount = collectedCounts.GetValueOrDefault(j.Id),
                totalCount = j.RoomId is { } r ? roomCounts.GetValueOrDefault(r) : allCount,
                folderPath = Path.Combine(FileTransferPaths.ResolveStorageRoot(options.Value), "collected",
                    $"{j.Id}_{FileTransferPaths.SanitizeFolderSegment(j.Name)}")
            }));
        });

        // ดาวน์โหลดไฟล์ของเครื่องเดียวในงานหนึ่ง (ปุ่ม "ดาวน์โหลด" รายแถว)
        app.MapGet("/api/files/collection-jobs/{id:int}/files/{clientGuid}/download", async (
            int id, string clientGuid, HttpRequest request, TeachingDbContext db, CoreDbContext coreDb, IOptions<FileTransferOptions> options) =>
        {
            var admin = await GetAuthorizedAdmin(request, coreDb);
            if (admin is null)
                return Results.Unauthorized();

            var file = await db.CollectedFiles.FirstOrDefaultAsync(f => f.JobId == id && f.ClientGuid == clientGuid);
            if (file is null)
                return Results.NotFound(new { error = "เครื่องนี้ยังไม่ได้ส่งไฟล์" });

            var collectedRoot = Path.Combine(FileTransferPaths.ResolveStorageRoot(options.Value), "collected");
            var fullPath = Path.Combine(collectedRoot, file.StoredRelativePath);
            if (!FileTransferPaths.IsPathInsideBase(fullPath, collectedRoot) || !System.IO.File.Exists(fullPath))
                return Results.NotFound(new { error = "ไฟล์หายไปจากดิสก์ Server แล้ว" });

            return Results.File(fullPath, "application/octet-stream", file.OriginalFileName);
        });

        // ประวัติการแจก + สถานะรายเครื่อง (ดูจากคำสั่ง DownloadFile ที่สั่งไป)
        app.MapGet("/api/files/distributed", async (HttpRequest request, TeachingDbContext db, CoreDbContext coreDb) =>
        {
            var admin = await GetAuthorizedAdmin(request, coreDb);
            if (admin is null)
                return Results.Unauthorized();

            var files = await db.DistributedFiles.OrderByDescending(f => f.UploadedAt).Take(30).ToListAsync();

            // payload ของคำสั่ง = {"distributedFileId":N,...} (ดู FilesWindow.DistributeButton_Click) - จับคู่ด้วยข้อความ
            var commands = await coreDb.ClientCommands
                .Where(c => c.CommandType == "DownloadFile" && c.PayloadJson != null)
                .OrderByDescending(c => c.CreatedAt).Take(2000).ToListAsync();
            var machineNames = await coreDb.ClientMachines.ToDictionaryAsync(c => c.ClientGuid, c => c.MachineName, StringComparer.OrdinalIgnoreCase);

            return Results.Ok(files.Select(f =>
            {
                var rows = commands
                    .Where(c => c.PayloadJson!.Replace(" ", "").Contains($"\"distributedFileId\":{f.Id},")
                                || c.PayloadJson!.Replace(" ", "").Contains($"\"distributedFileId\":{f.Id}}}"))
                    .GroupBy(c => c.ClientGuid, StringComparer.OrdinalIgnoreCase)
                    .Select(g =>
                    {
                        var latest = g.OrderByDescending(c => c.CreatedAt).First();
                        return new
                        {
                            clientGuid = latest.ClientGuid,
                            machineName = machineNames.GetValueOrDefault(latest.ClientGuid) ?? latest.ClientGuid,
                            // received / failed / waiting
                            status = latest.ExecutionStatus switch
                            {
                                CommandExecutionStatus.Succeeded => "received",
                                CommandExecutionStatus.Failed or CommandExecutionStatus.TimedOut or CommandExecutionStatus.Expired => "failed",
                                _ => "waiting"
                            },
                            message = latest.ExecutionMessage
                        };
                    })
                    .OrderBy(r => r.machineName).ToList();

                return new
                {
                    f.Id,
                    fileName = f.OriginalFileName,
                    f.SizeBytes,
                    f.UploadedAt,
                    f.UploadedByUsername,
                    rows
                };
            }));
        });

        return app;
    }
}
