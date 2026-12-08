using System.Net.Http;
using Microsoft.Extensions.Configuration;
using System.Text.Json;
using Microsoft.Win32;

namespace OnionProcOparetor.ExamShell.Services;

/// <summary>
/// หา "เครื่องนี้คือใคร (GUID/ชื่อ)" และ "Server อยู่ที่ไหน" แบบเดียวกับ AgentTray (ServerUrlOrder + ClientIdentity):
///  - ถาม Agent local GET /status (clientGuid, machineName, serverBaseUrl, usingFallback) ก่อน
///  - GUID สำรอง: HKLM\SOFTWARE\OnionProcOparetor\ClientGuid (อ่านอย่างเดียว ไม่เขียนเด็ดขาด)
///  - URL สำรอง: appsettings.json ข้าง exe (ServerSettings:BaseUrl/FallbackBaseUrl, M1-6 เขียนตอนติดตั้ง)
/// ไม่เก็บอะไรลงดิสก์ (disk freeze) - ถามใหม่ทุกครั้งที่เปิด
/// </summary>
public static class ShellBootstrap
{
    public sealed record Identity(string Guid, string MachineName, IReadOnlyList<string> Urls);

    public static async Task<Identity?> ResolveAsync(ShellOptions o)
    {
        var status = await QueryAgentStatusAsync(o.AgentUrl);

        var guid = o.Guid ?? status?.Guid ?? ReadGuidFromRegistry();
        if (string.IsNullOrWhiteSpace(guid)) return null;

        var machine = o.MachineName ?? status?.MachineName ?? Environment.MachineName;
        return new Identity(guid, machine, await BuildUrlsAsync(o, status));
    }

    /// <summary>เรียกซ้ำเมื่อต่อ Server ไม่ได้ (Agent อาจสลับ LAN/Tailscale ไปแล้ว)</summary>
    public static async Task<IReadOnlyList<string>> RefreshUrlsAsync(ShellOptions o) =>
        await BuildUrlsAsync(o, o.Server is null ? await QueryAgentStatusAsync(o.AgentUrl) : null);

    private static Task<IReadOnlyList<string>> BuildUrlsAsync(ShellOptions o, AgentStatus? status)
    {
        var list = new List<string>();
        void Add(string? u)
        {
            if (string.IsNullOrWhiteSpace(u)) return;
            u = u.Trim().TrimEnd('/');
            if (!list.Contains(u, StringComparer.OrdinalIgnoreCase)) list.Add(u);
        }

        if (!string.IsNullOrWhiteSpace(o.Server))
        {
            Add(o.Server);
            return Task.FromResult<IReadOnlyList<string>>(list);
        }

        Add(status?.ServerBaseUrl);           // URL ที่ Agent ใช้อยู่จริง ลองก่อนเสมอ
        try
        {
            var cfg = new ConfigurationBuilder()
                .SetBasePath(AppContext.BaseDirectory)
                .AddJsonFile("appsettings.json", optional: true)
                .Build();
            Add(cfg["ServerSettings:BaseUrl"]);
            Add(cfg["ServerSettings:FallbackBaseUrl"]);
        }
        catch { /* ไฟล์เสีย - ใช้เท่าที่มี */ }
        return Task.FromResult<IReadOnlyList<string>>(list);
    }

    private sealed record AgentStatus(string? Guid, string? MachineName, string? ServerBaseUrl);

    private static async Task<AgentStatus?> QueryAgentStatusAsync(string agentUrl)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            var json = await http.GetStringAsync(agentUrl.TrimEnd('/') + "/status");
            using var doc = JsonDocument.Parse(json);
            string? S(string n) => doc.RootElement.TryGetProperty(n, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
            return new AgentStatus(S("clientGuid"), S("machineName"), S("serverBaseUrl"));
        }
        catch
        {
            return null;
        }
    }

    private static string? ReadGuidFromRegistry()
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = baseKey.OpenSubKey(@"SOFTWARE\OnionProcOparetor", writable: false);
            var v = key?.GetValue("ClientGuid") as string;
            return !string.IsNullOrWhiteSpace(v) && System.Guid.TryParse(v, out _) ? v : null;
        }
        catch
        {
            return null;
        }
    }
}
