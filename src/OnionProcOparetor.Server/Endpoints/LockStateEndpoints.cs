using Microsoft.EntityFrameworkCore;
using OnionProcOparetor.Server.Data;
using OnionProcOparetor.Server.Models;
using static OnionProcOparetor.Server.Endpoints.AuthHelpers;

namespace OnionProcOparetor.Server.Endpoints;

/// <summary>
/// P1-C (2026-11-11): แถบ "ล็อกอยู่ N เครื่อง" บนหน้าแรกของ Console
/// Agent ไม่รายงานสถานะล็อกจอกลับมา - Server จึงอนุมานจากคำสั่งล่าสุดที่สำเร็จของแต่ละเครื่อง:
/// คำสั่งล่าสุดเป็น LockWorkstation = ล็อกอยู่ · UnlockWorkstation = ไม่ล็อก (ผู้ใช้ทำงานผ่าน Console ได้ผลเท่ากันแม้ปิด Console)
/// ข้อจำกัด: เครื่องที่รีบูต/ปลดด้วยรหัสฉุกเฉินจะยังนับว่าล็อกจนกว่าจะมีคำสั่งใหม่ - Console นับเฉพาะเครื่องที่ออนไลน์อยู่
/// </summary>
public static class LockStateEndpoints
{
    public static WebApplication MapLockStateEndpoints(this WebApplication app)
    {
        app.MapGet("/api/lock-state", async (HttpRequest request, CoreDbContext db) =>
        {
            var admin = await GetAuthorizedAdmin(request, db);
            if (admin is null)
                return Results.Unauthorized();

            // คำสั่งล็อก/ปลดล็อกที่ผู้รับทำสำเร็จ ภายใน 24 ชม. (เกินนั้นเครื่องรีบูตไปแล้วแน่นอน - disk freeze)
            var since = DateTime.UtcNow.AddHours(-24);
            var commands = await db.ClientCommands
                .Where(c => (c.CommandType == "LockWorkstation" || c.CommandType == "UnlockWorkstation")
                            && c.ExecutionStatus == CommandExecutionStatus.Succeeded
                            && c.CreatedAt >= since)
                .Select(c => new { c.ClientGuid, c.CommandType, c.CreatedAt })
                .ToListAsync();

            var latest = commands
                .GroupBy(c => c.ClientGuid, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.OrderByDescending(c => c.CreatedAt).First())
                .ToList();

            var locked = latest.Where(c => c.CommandType == "LockWorkstation").ToList();
            return Results.Ok(new
            {
                lockedClientGuids = locked.Select(c => c.ClientGuid).ToList(),
                lastLockedAt = locked.Count == 0 ? (DateTime?)null : locked.Max(c => c.CreatedAt)
            });
        });

        return app;
    }
}
