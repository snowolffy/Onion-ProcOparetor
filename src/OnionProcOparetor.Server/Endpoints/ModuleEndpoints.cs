using OnionProcOparetor.Server.Data;
using OnionProcOparetor.Server.Services;
using static OnionProcOparetor.Server.Endpoints.AuthHelpers;

namespace OnionProcOparetor.Server.Endpoints;

record SetModuleEnabledRequest(bool Enabled);

/// <summary>
/// รายการโมดูล + สวิตช์เปิด/ปิด (M0-1, 2026-11-10)
/// GET  /api/modules        - ทุกคนที่ล็อกอินแล้ว (Console/OnlineConsole ใช้ซ่อนเมนู)
/// PUT  /api/modules/{key}  - Admin เท่านั้น body { enabled: bool }
/// </summary>
public static class ModuleEndpoints
{
    public static WebApplication MapModuleEndpoints(this WebApplication app)
    {
        app.MapGet("/api/modules", async (HttpRequest request, CoreDbContext db, ModuleService modules) =>
        {
            var admin = await GetAuthorizedAdmin(request, db);
            if (admin is null) return Results.Unauthorized();

            var enabled = await modules.GetEnabledKeysAsync();
            return Results.Ok(AppModules.All.Select(m => new
            {
                key = m.Key,
                name = m.DisplayName,
                enabled = enabled.Contains(m.Key)
            }));
        });

        app.MapPut("/api/modules/{key}", async (string key, SetModuleEnabledRequest req, HttpRequest request,
            CoreDbContext db, ModuleService modules, IActivityLogService activityLog) =>
        {
            var admin = await GetAuthorizedAdmin(request, db);
            if (admin is null) return Results.Unauthorized();
            if (admin.HasDefaultPassword) return Results.Json(new { error = "Password change required before continuing." }, statusCode: 403);
            if (RequireAdmin(admin) is { } forbidden) return forbidden;

            var module = AppModules.Find(key);
            if (module is null) return Results.NotFound(new { error = "ไม่รู้จักโมดูลนี้" });

            await modules.SetEnabledAsync(db, module.Key, req.Enabled);
            await activityLog.LogAdminActionAsync(admin, "ModuleSwitchChanged",
                $"{admin.Username} {(req.Enabled ? "เปิด" : "ปิด")}โมดูล {module.DisplayName}");

            return Results.Ok(new { key = module.Key, name = module.DisplayName, enabled = req.Enabled });
        });

        return app;
    }
}
