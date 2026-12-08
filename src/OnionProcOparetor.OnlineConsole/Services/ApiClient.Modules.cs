using System.Net.Http.Json;
using OnionProcOparetor.OnlineConsole.Models;

namespace OnionProcOparetor.OnlineConsole.Services;

/// <summary>Modules + menu preferences part of ApiClient (M0-3, 2026-11-10). Mirrors Console/Services/ApiClient.Modules.cs.</summary>
public partial class ApiClient
{
    private sealed class ServerMessage
    {
        public string? Error { get; set; }
        public string? Message { get; set; }
    }

    private static async Task<string> ReadServerMessageAsync(HttpResponseMessage response, string fallback)
    {
        try
        {
            var body = await response.Content.ReadFromJsonAsync<ServerMessage>();
            if (!string.IsNullOrWhiteSpace(body?.Message)) return body.Message;
            if (!string.IsNullOrWhiteSpace(body?.Error)) return body.Error;
        }
        catch
        {
            // not JSON - use the fallback
        }
        return fallback;
    }

    /// <summary>Modules and whether each is on. null = could not ask - callers must treat that as "all on", never hide everything.</summary>
    public async Task<List<ModuleDto>?> GetModulesAsync()
    {
        try
        {
            return await _httpClient.GetFromJsonAsync<List<ModuleDto>>("/api/modules");
        }
        catch (Exception)
        {
            return null;
        }
    }

    public async Task<(bool Success, string Message)> SetModuleEnabledAsync(string key, bool enabled)
    {
        try
        {
            var response = await _httpClient.PutAsJsonAsync($"/api/modules/{key}", new { enabled });
            return response.IsSuccessStatusCode
                ? (true, enabled ? "เปิดโมดูลแล้ว" : "ปิดโมดูลแล้ว")
                : (false, await ReadServerMessageAsync(response, $"เปลี่ยนสวิตช์ไม่สำเร็จ: {response.StatusCode}"));
        }
        catch (Exception ex)
        {
            return (false, $"เกิดข้อผิดพลาด: {ex.Message}");
        }
    }

    public async Task<List<ModuleDetailDto>?> GetModuleDetailsAsync()
    {
        try
        {
            return await _httpClient.GetFromJsonAsync<List<ModuleDetailDto>>("/api/modules/details");
        }
        catch (Exception)
        {
            return null;
        }
    }

    public async Task<(bool Success, string Message, PurgeModuleDataResult? Result)> PurgeModuleDataAsync(string key, string confirmName)
    {
        try
        {
            var response = await _httpClient.PostAsJsonAsync($"/api/modules/{key}/purge-data", new { confirmName });
            if (!response.IsSuccessStatusCode)
            {
                return (false, await ReadServerMessageAsync(response, $"ลบข้อมูลไม่สำเร็จ: {response.StatusCode}"), null);
            }
            var result = await response.Content.ReadFromJsonAsync<PurgeModuleDataResult>();
            return (true, "ลบข้อมูลโมดูลแล้ว", result);
        }
        catch (Exception ex)
        {
            return (false, $"เกิดข้อผิดพลาด: {ex.Message}", null);
        }
    }

    private sealed class UiPrefsDto
    {
        public List<string> CollapsedGroups { get; set; } = new();
    }

    /// <summary>Menu groups this account has collapsed (stored on the Server, per account). Unreadable = nothing collapsed.</summary>
    public async Task<HashSet<string>> GetCollapsedNavGroupsAsync()
    {
        try
        {
            var dto = await _httpClient.GetFromJsonAsync<UiPrefsDto>("/api/admin/ui-prefs");
            return new HashSet<string>(dto?.CollapsedGroups ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public async Task<bool> SaveCollapsedNavGroupsAsync(IEnumerable<string> groups)
    {
        try
        {
            var response = await _httpClient.PutAsJsonAsync("/api/admin/ui-prefs", new { collapsedGroups = groups.ToList() });
            return response.IsSuccessStatusCode;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
