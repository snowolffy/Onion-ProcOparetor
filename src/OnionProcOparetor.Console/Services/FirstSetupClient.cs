using System.Net;
using System.Net.Http;
using System.Net.Http.Json;

namespace OnionProcOparetor.Console.Services;

/// <summary>
/// P2-C4: เรียก endpoint ที่ไม่ต้อง login ของ "ตั้งค่าครั้งแรก" (GET /api/auth/setup-status, POST /api/auth/setup)
/// แยกจาก ApiClient เพราะเรียกก่อนมี token และก่อนเลือกว่าจะ login หรือไม่ (ใช้ pinning handler ตัวเดียวกัน)
/// </summary>
public static class FirstSetupClient
{
    private static HttpClient Create(string baseUrl) => new(ServerCertificatePinning.CreateHandler())
    {
        BaseAddress = new Uri(baseUrl),
        Timeout = TimeSpan.FromSeconds(6)
    };

    /// <summary>true = Server ยังไม่มีบัญชีเลย · false = มีแล้ว · null = เช็คไม่ได้ (Server เก่า/ต่อไม่ติด -> แสดงหน้าล็อกอินปกติ)</summary>
    public static async Task<bool?> IsSetupNeededAsync(string baseUrl)
    {
        try
        {
            using var http = Create(baseUrl);
            var res = await http.GetAsync("/api/auth/setup-status");
            if (!res.IsSuccessStatusCode)
            {
                return null;
            }
            var body = await res.Content.ReadFromJsonAsync<StatusDto>();
            return body?.SetupNeeded;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>สร้าง admin คนแรก · AlreadySetUp = มีคนตั้งไปก่อนแล้ว (409)</summary>
    public static async Task<(bool Success, bool AlreadySetUp, string Message)> CreateFirstAdminAsync(
        string baseUrl, string username, string displayName, string password)
    {
        try
        {
            using var http = Create(baseUrl);
            var res = await http.PostAsJsonAsync("/api/auth/setup", new { username, displayName, password });
            if (res.IsSuccessStatusCode)
            {
                return (true, false, "สร้างบัญชีสำเร็จ");
            }
            if (res.StatusCode == HttpStatusCode.Conflict)
            {
                return (false, true, "มีผู้ตั้งค่าไปแล้ว");
            }
            string? detail = null;
            try
            {
                var err = await res.Content.ReadFromJsonAsync<ErrDto>();
                detail = err?.Message ?? err?.Error;
            }
            catch { }
            return (false, false, $"ตั้งค่าไม่สำเร็จ: {detail ?? res.StatusCode.ToString()}");
        }
        catch (Exception ex)
        {
            return (false, false, $"ต่อ server ไม่ได้: {ex.Message}");
        }
    }

    private sealed record StatusDto(bool SetupNeeded);
    private sealed record ErrDto(string? Error, string? Message);
}
