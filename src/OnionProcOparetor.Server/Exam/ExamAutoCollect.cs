using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using OnionProcOparetor.Server.Data;
using OnionProcOparetor.Server.Hubs;
using OnionProcOparetor.Server.Models;
using OnionProcOparetor.Server.Services;

namespace OnionProcOparetor.Server.Exam;

/// <summary>
/// เก็บไฟล์อัตโนมัติตอนหมดเวลา (M1-7) - ใช้โมเดลงานเก็บไฟล์เดิมของ FileTransfer (teaching.db FileCollectionJobs)
/// และคำสั่ง "CollectFile" {jobId} ตัวเดิมที่ Console ปุ่ม "ขอไฟล์" ใช้ → Agent/AgentTray ไม่ต้องมีทางอัปโหลดใหม่
///
/// กติกา (idempotent):
/// - 1 รอบ = 1 งานตลอดชีวิตรอบ: id เก็บที่ ExamRound.CollectionJobId · มีค่าแล้วไม่สร้าง/ไม่ส่งคำสั่งซ้ำ
///   แม้ครูต่อเวลาแล้วหมดอีกรอบ (ครูกด "ขอซ้ำ" ที่หน้าไฟล์เองได้)
/// - Server รีสตาร์ตกลางทาง (สร้างงานแล้วแต่ยังไม่ได้บันทึก id ลงรอบ): หางานด้วยชื่อ "สอบ #{roundId}:" ก่อนสร้างใหม่
/// - เงื่อนไข: ชุดสอบเปิด CollectFilesOnEnd + โมดูล teaching เปิด (ปิดอยู่ = ข้ามเงียบๆ ลองใหม่ทุกรอบ worker จนกว่ารอบจะจบ)
/// - FileCollectionJob ไม่มีช่อง "โฟลเดอร์" - CollectPattern ไปที่ FileNamePattern (ตัวกรองของหน้าต่างเลือกไฟล์)
///   ส่วน CollectFolder ใส่ในชื่องานเป็นข้อมูลให้ครูเห็น (ฝั่ง Agent ยังให้นักเรียนเลือกไฟล์เองเหมือนปุ่ม "ขอไฟล์")
/// - คำสั่งไปทุกเครื่องในรอบที่ไม่ถูกเอาออก (ออฟไลน์ก็สร้างคำสั่ง แต่หมดอายุตามกติกาคำสั่งเหตุการณ์ 3 นาที)
/// </summary>
public static class ExamAutoCollect
{
    public static string JobNamePrefix(int roundId) => $"สอบ #{roundId}:";

    /// <returns>true = ลงมือสร้างงาน/ส่งคำสั่งแล้วในรอบนี้</returns>
    public static async Task<bool> TryRunAsync(IServiceProvider sp, ExamDbContext db, CoreDbContext coreDb, ExamRound round,
        List<ExamRoundClient> rows, ILogger logger, CancellationToken ct)
    {
        if (round.CollectionJobId is not null) return false;
        var set = await db.ExamSets.AsNoTracking().FirstOrDefaultAsync(s => s.Id == round.SetId, ct);
        if (set is null || !set.CollectFilesOnEnd) return false;

        var modules = sp.GetRequiredService<ModuleService>();
        if (!await modules.IsEnabledAsync("teaching")) return false;

        var teaching = sp.GetRequiredService<TeachingDbContext>();
        var prefix = JobNamePrefix(round.Id);
        var job = await teaching.FileCollectionJobs.FirstOrDefaultAsync(j => j.Name.StartsWith(prefix), ct);
        if (job is null)
        {
            var name = $"{prefix} {round.Title}";
            if (!string.IsNullOrWhiteSpace(set.CollectFolder)) name += $" (โฟลเดอร์ {set.CollectFolder!.Trim()})";
            job = new FileCollectionJob
            {
                Name = name,
                FileNamePattern = string.IsNullOrWhiteSpace(set.CollectPattern) ? null : set.CollectPattern.Trim(),
                RoomId = null,
                ClosesAt = null,
                CreatedAt = DateTime.UtcNow,
                CreatedByUsername = "system:exam"
            };
            teaching.FileCollectionJobs.Add(job);
            await teaching.SaveChangesAsync(ct);
        }

        // บันทึก id ลงรอบทันที (ก่อนส่งคำสั่ง) - ถ้าล้มตรงนี้ รอบหน้าจะเจองานเดิมด้วยชื่อ
        round.CollectionJobId = job.Id;
        await db.SaveChangesAsync(ct);

        var removed = rows.Where(r => r.Removed).Select(r => r.ClientGuid).ToHashSet();
        var rowGuids = rows.Select(r => r.ClientGuid).ToList();
        var machines = round.TargetAll
            ? await coreDb.ClientMachines.AsNoTracking().ToListAsync(ct)
            : await coreDb.ClientMachines.AsNoTracking().Where(m => rowGuids.Contains(m.ClientGuid)).ToListAsync(ct);
        var targets = machines.Where(m => !removed.Contains(m.ClientGuid)).ToList();

        var now = DateTime.UtcNow;
        var payload = JsonSerializer.Serialize(new { jobId = job.Id });
        var commands = targets.Select(m => new ClientCommand
        {
            ClientGuid = m.ClientGuid,
            CommandType = "CollectFile",
            PayloadJson = payload,
            CreatedAt = now,
            Status = ClientCommandStatus.Pending,
            ExpiresAt = CommandExpiry.ComputeExpiry("CollectFile", now),
            BatchId = $"exam-collect-{round.Id}",
            ExecutionStatus = CommandExecutionStatus.Pending
        }).ToList();
        coreDb.ClientCommands.AddRange(commands);
        await coreDb.SaveChangesAsync(ct);

        var hub = sp.GetRequiredService<IHubContext<LabHub>>();
        foreach (var c in commands)
            await hub.Clients.SendCommandToAgent(c.ClientGuid, c.Id, c.CommandType, c.PayloadJson);

        ExamLogic.AddEvent(db, round.Id, "Note",
            $"หมดเวลา: สร้างงานเก็บไฟล์ #{job.Id} และส่งคำสั่งขอไฟล์ให้ {commands.Count} เครื่อง");
        await db.SaveChangesAsync(ct);
        logger.LogInformation("รอบสอบ {RoundId}: สร้างงานเก็บไฟล์ {JobId} ส่งคำสั่ง {Count} เครื่อง", round.Id, job.Id, commands.Count);
        return true;
    }
}
