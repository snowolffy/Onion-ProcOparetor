using System.Net.Http;
using System.Text.Json;

namespace OnionProcOparetor.AgentTray.Services;

/// <summary>
/// เรียงลำดับ URL ของ Server (LAN / Tailscale) ตามที่ Agent ใช้อยู่จริง (C1, 2026-11-10)
///
/// เดิม Tray ลอง LAN ก่อนทุกครั้ง (รอ 10 วิ) แล้วค่อย Tailscale ทำให้เครื่องที่ Agent ต่อผ่าน
/// Tailscale อยู่แล้วต้องรอ LAN timeout ฟรีๆ ทุกครั้งที่ล็อกอิน · ตอนนี้ถาม Agent GET /status
/// (serverBaseUrl, usingFallback) ก่อน แล้วลอง URL ที่ Agent ใช้อยู่เป็นอันดับแรก
/// ถ้าถาม Agent ไม่ได้ (timeout/ไม่ตอบ) ใช้ลำดับเดิม primary แล้ว fallback
/// ไม่เก็บอะไรลงดิสก์ (disk freeze) - ถามใหม่ทุกครั้งที่จะใช้
/// </summary>
public static class ServerUrlOrder
{
    /// <summary>Base URL ของ Agent local API - เปลี่ยนได้เฉพาะเพื่อทดสอบ</summary>
    public static string AgentBaseUrl { get; set; } = "http://localhost:8788";

    private static readonly TimeSpan AgentQueryTimeout = TimeSpan.FromSeconds(2);

    public static async Task<IReadOnlyList<string>> GetOrderedAsync(string primaryBaseUrl, string? fallbackBaseUrl)
    {
        var hasFallback = !string.IsNullOrWhiteSpace(fallbackBaseUrl);
        if (!hasFallback)
        {
            return new[] { primaryBaseUrl };
        }

        var fallbackFirst = await AgentUsesFallbackAsync(primaryBaseUrl, fallbackBaseUrl!);
        return fallbackFirst
            ? new[] { fallbackBaseUrl!, primaryBaseUrl }
            : new[] { primaryBaseUrl, fallbackBaseUrl! };
    }

    /// <summary>true เฉพาะเมื่อ Agent ตอบแล้วยืนยันว่าตอนนี้ใช้ fallback · ตอบไม่ได้/ไม่แน่ใจ = false (ลำดับเดิม)</summary>
    private static async Task<bool> AgentUsesFallbackAsync(string primary, string fallback)
    {
        try
        {
            using var http = new HttpClient { Timeout = AgentQueryTimeout };
            var json = await http.GetStringAsync(AgentBaseUrl.TrimEnd('/') + "/status");
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.TryGetProperty("serverBaseUrl", out var urlEl) && urlEl.ValueKind == JsonValueKind.String)
            {
                var active = Normalize(urlEl.GetString());
                if (active == Normalize(fallback)) return true;
                if (active == Normalize(primary)) return false;
            }

            return root.TryGetProperty("usingFallback", out var fbEl) && fbEl.ValueKind == JsonValueKind.True;
        }
        catch
        {
            return false;
        }
    }

    private static string Normalize(string? url) => (url ?? string.Empty).Trim().TrimEnd('/').ToLowerInvariant();
}
