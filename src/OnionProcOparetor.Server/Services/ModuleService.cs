using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using OnionProcOparetor.Server.Data;
using OnionProcOparetor.Server.Models;

namespace OnionProcOparetor.Server.Services;

/// <summary>
/// สถานะเปิด/ปิดโมดูล (M0-1, 2026-11-10) - อ่านจากตาราง ModuleSwitches ใน core.db แล้ว cache ไว้ในหน่วยความจำ
/// เพราะถูกเช็คทุก request ที่เข้า endpoint ของโมดูล (40 Agent poll ทุก 30 วิ) ไม่มีแถว = เปิด
/// </summary>
public class ModuleService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ConcurrentDictionary<string, bool> _cache = new(StringComparer.OrdinalIgnoreCase);
    private volatile bool _loaded;
    private readonly SemaphoreSlim _loadLock = new(1, 1);

    public ModuleService(IServiceScopeFactory scopeFactory)
    {
        _scopeFactory = scopeFactory;
    }

    private async Task EnsureLoadedAsync()
    {
        if (_loaded) return;
        await _loadLock.WaitAsync();
        try
        {
            if (_loaded) return;
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
            _cache.Clear();
            foreach (var s in await db.ModuleSwitches.AsNoTracking().ToListAsync())
            {
                _cache[s.Key] = s.IsEnabled;
            }
            _loaded = true;
        }
        finally
        {
            _loadLock.Release();
        }
    }

    public async Task<bool> IsEnabledAsync(string key)
    {
        await EnsureLoadedAsync();
        return !_cache.TryGetValue(key, out var enabled) || enabled;
    }

    /// <summary>รหัสโมดูลที่เปิดอยู่ทั้งหมด (ไม่รวม core/activitylog ที่ปิดไม่ได้) - ใช้ใน /api/poll และ /api/modules</summary>
    public async Task<List<string>> GetEnabledKeysAsync()
    {
        await EnsureLoadedAsync();
        return AppModules.All
            .Where(m => !_cache.TryGetValue(m.Key, out var enabled) || enabled)
            .Select(m => m.Key)
            .ToList();
    }

    public async Task SetEnabledAsync(CoreDbContext db, string key, bool enabled)
    {
        var row = await db.ModuleSwitches.FirstOrDefaultAsync(m => m.Key == key);
        if (row is null)
        {
            row = new ModuleSwitch { Key = key };
            db.ModuleSwitches.Add(row);
        }
        row.IsEnabled = enabled;
        row.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();

        await EnsureLoadedAsync();
        _cache[key] = enabled;
    }

    /// <summary>ให้โหลดใหม่จาก DB ตอนเรียกครั้งถัดไป (เช่นหลัง restore core.db)</summary>
    public void Invalidate() => _loaded = false;
}

/// <summary>
/// ตัวกรอง endpoint ของโมดูลที่ปิดอยู่ (M0-1) - เช็คจาก prefix ของ path ใน AppModules
/// ตอบ 503 + JSON { error: "module_disabled", module, message } ให้ Console/Agent เห็นชัดว่าโมดูลปิดอยู่
/// (ไม่ใช่ 404 ที่ดูเหมือน endpoint หาย)
/// </summary>
public class ModuleGateMiddleware
{
    private readonly RequestDelegate _next;

    public ModuleGateMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context, ModuleService modules)
    {
        var module = AppModules.FindByPath(context.Request.Path);
        if (module is not null && !await modules.IsEnabledAsync(module.Key))
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            await context.Response.WriteAsJsonAsync(new
            {
                error = "module_disabled",
                module = module.Key,
                message = $"โมดูล {module.DisplayName} ปิดอยู่ (Admin เปิดได้ที่หน้าตั้งค่า)"
            });
            return;
        }

        await _next(context);
    }
}
