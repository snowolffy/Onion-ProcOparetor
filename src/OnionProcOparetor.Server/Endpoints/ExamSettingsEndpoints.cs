using Microsoft.EntityFrameworkCore;
using OnionProcOparetor.Server.Data;
using OnionProcOparetor.Server.Exam;
using OnionProcOparetor.Server.Models;
using static OnionProcOparetor.Server.Endpoints.ExamEndpointHelpers;

namespace OnionProcOparetor.Server.Endpoints;

record ExamForbiddenListRequest(List<string>? Names);

/// <summary>
/// ตั้งค่าระบบสอบ (P2-E6) - รายการโปรแกรมต้องห้ามที่ Agent ปิดระหว่างสอบ · Admin เท่านั้น
/// GET/PUT /api/exam/settings/forbidden-processes · PUT ปฏิเสธทั้งคำขอถ้ามีชื่อที่ห้ามใส่ (NetSupport/ระบบ/ของเรา)
/// </summary>
public static class ExamSettingsEndpoints
{
    public static WebApplication MapExamSettingsEndpoints(this WebApplication app)
    {
        var g = app.MapGroup("/api/exam/settings");

        g.MapGet("/forbidden-processes", async (HttpRequest request, CoreDbContext core, ExamDbContext db) =>
        {
            var (admin, fail) = await AuthorizeAsync(request, core);
            if (fail is not null) return fail;
            if (admin!.Role != AdminRole.Admin) return Forbid("เฉพาะ Admin");

            var row = await db.ExamSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == 1);
            var names = row is null ? ExamForbiddenList.Defaults.ToList() : ExamForbiddenList.Parse(row.ForbiddenProcessesJson);
            return Results.Ok(new { names, defaults = ExamForbiddenList.Defaults, updatedAt = row?.UpdatedAt });
        });

        g.MapPut("/forbidden-processes", async (ExamForbiddenListRequest req, HttpRequest request, CoreDbContext core, ExamDbContext db) =>
        {
            var (admin, fail) = await AuthorizeAsync(request, core);
            if (fail is not null) return fail;
            if (admin!.Role != AdminRole.Admin) return Forbid("เฉพาะ Admin");
            if (req.Names is null) return Bad("invalid", "ต้องส่งรายการ names");

            var clean = new List<string>();
            foreach (var raw in req.Names)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var n = ExamForbiddenList.Normalize(raw);
                if (n is null) return Bad("invalid_name", $"ชื่อโปรแกรมไม่ถูกต้อง: \"{raw}\"");
                if (ExamForbiddenList.IsProtected(n))
                    return Bad("protected_process", $"\"{n}\" ห้ามใส่ในรายการ (NetSupport / โปรแกรมระบบ / โปรแกรมของระบบนี้ ถูกปกป้องเสมอ)");
                if (!clean.Contains(n)) clean.Add(n);
            }
            if (clean.Count > ExamForbiddenList.MaxEntries)
                return Bad("too_many", $"ใส่ได้ไม่เกิน {ExamForbiddenList.MaxEntries} รายการ");

            var row = await db.ExamSettings.FirstOrDefaultAsync(s => s.Id == 1);
            if (row is null)
            {
                row = new ExamSettings { Id = 1 };
                db.ExamSettings.Add(row);
            }
            row.ForbiddenProcessesJson = ExamForbiddenList.Serialize(clean);
            row.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
            return Results.Ok(new { names = clean, updatedAt = row.UpdatedAt });
        });

        return app;
    }
}
