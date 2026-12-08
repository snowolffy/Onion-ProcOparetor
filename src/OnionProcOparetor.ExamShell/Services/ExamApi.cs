using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace OnionProcOparetor.ExamShell.Services;

public static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
}

/// <summary>ผลของการเรียก API หนึ่งครั้ง · Reachable=false = ต่อ Server ไม่ได้เลย/หมดเวลา (ไม่มี Status)</summary>
public sealed record ApiResult(bool Reachable, int Status, string? Error, string? Message, string? Body)
{
    public bool Ok => Reachable && Status is >= 200 and < 300;

    public T? As<T>() where T : class
    {
        if (string.IsNullOrWhiteSpace(Body)) return null;
        try { return JsonSerializer.Deserialize<T>(Body, Json.Options); }
        catch { return null; }
    }
}

/// <summary>
/// ตัวเรียก Server ของ Shell: ใส่ X-Agent-Guid ทุกคำขอ · timeout 10 วิต่อครั้ง · ต่อ URL หลักไม่ได้ลองอีก URL
/// (LAN/Tailscale) แล้วจำตัวที่ใช้ได้ · ถ้าลองหมดแล้วจะถาม Agent /status ใหม่ (Agent อาจสลับ URL ไปแล้ว)
/// ไม่เก็บอะไรลงดิสก์ (disk freeze) · ไม่ throw: ทุกอย่างกลับมาเป็น ApiResult
/// </summary>
public sealed class ExamApi
{
    private readonly HttpClient _http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private readonly object _lock = new();
    private readonly Func<Task<IReadOnlyList<string>>> _refreshUrls;
    private List<string> _urls;
    private DateTime _lastRefresh = DateTime.MinValue;

    public ExamApi(string clientGuid, IReadOnlyList<string> urls, Func<Task<IReadOnlyList<string>>> refreshUrls)
    {
        ClientGuid = clientGuid;
        _urls = urls.ToList();
        _refreshUrls = refreshUrls;
    }

    public string ClientGuid { get; }

    /// <summary>ทดสอบเท่านั้น (--script "block:on"): จำลองเครือข่ายขาด - ทุกคำขอคืน "ต่อไม่ได้" ทันที</summary>
    public bool DebugBlocked { get; set; }

    public string? ActiveBase
    {
        get { lock (_lock) return _urls.FirstOrDefault(); }
    }

    public Task<ApiResult> GetAsync(string path, int timeoutSec = 10, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, path, null, timeoutSec, ct);

    public Task<ApiResult> PostAsync(string path, object? body, int timeoutSec = 10, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, path, body ?? new { }, timeoutSec, ct);

    public Task<ApiResult> PutAsync(string path, object body, int timeoutSec = 10, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Put, path, body, timeoutSec, ct);

    public async Task<ApiResult> SendAsync(HttpMethod method, string path, object? body, int timeoutSec, CancellationToken ct)
    {
        for (var round = 0; round < 2; round++)
        {
            List<string> urls;
            lock (_lock) urls = _urls.ToList();

            foreach (var baseUrl in urls)
            {
                var r = await TrySendAsync(baseUrl, method, path, body, timeoutSec, ct);
                if (r.Reachable)
                {
                    // จำ URL ที่ใช้ได้ไว้หน้าสุด
                    lock (_lock)
                    {
                        if (_urls.Count > 1 && _urls[0] != baseUrl)
                        {
                            _urls.Remove(baseUrl);
                            _urls.Insert(0, baseUrl);
                        }
                    }
                    return r;
                }
                if (ct.IsCancellationRequested) return r;
            }

            // ทุก URL ต่อไม่ได้ - ถาม Agent ว่าตอนนี้ใช้ URL ไหน (จำกัดทุก 10 วิ) แล้วลองอีกรอบถ้าได้ URL ใหม่
            if (round == 0 && DateTime.UtcNow - _lastRefresh > TimeSpan.FromSeconds(10))
            {
                _lastRefresh = DateTime.UtcNow;
                var fresh = await _refreshUrls();
                var changed = false;
                lock (_lock)
                {
                    foreach (var u in fresh.Reverse())
                    {
                        if (!_urls.Contains(u)) { _urls.Insert(0, u); changed = true; }
                    }
                }
                if (changed) continue;
            }
            break;
        }
        return new ApiResult(false, 0, null, null, null);
    }

    private async Task<ApiResult> TrySendAsync(string baseUrl, HttpMethod method, string path, object? body, int timeoutSec, CancellationToken ct)
    {
        if (DebugBlocked) return new ApiResult(false, 0, null, null, null);
        try
        {
            using var req = new HttpRequestMessage(method, baseUrl.TrimEnd('/') + path);
            req.Headers.TryAddWithoutValidation("X-Agent-Guid", ClientGuid);
            if (body is not null)
                req.Content = new StringContent(JsonSerializer.Serialize(body, Json.Options), Encoding.UTF8, "application/json");

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(timeoutSec));
            using var resp = await _http.SendAsync(req, cts.Token);
            var text = await resp.Content.ReadAsStringAsync(cts.Token);

            string? error = null, message = null;
            if (!resp.IsSuccessStatusCode && text.Length > 0 && text[0] == '{')
            {
                try
                {
                    using var doc = JsonDocument.Parse(text);
                    if (doc.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String) error = e.GetString();
                    if (doc.RootElement.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String) message = m.GetString();
                }
                catch { /* ไม่ใช่ JSON ตามสัญญา - ใช้แค่ status */ }
            }
            return new ApiResult(true, (int)resp.StatusCode, error, message, text);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // HttpRequestException / timeout / DNS - ถือว่า "ต่อไม่ได้"
            return new ApiResult(false, 0, null, null, null);
        }
        catch (OperationCanceledException)
        {
            return new ApiResult(false, 0, null, null, null);
        }
    }

    private sealed class TimeDto { public DateTime ServerNowUtc { get; set; } }

    /// <summary>
    /// P2-E7: ถามเวลา Server (GET /api/exam/agent/time) แล้วป้อนเข้า ExamClock เป็นตัวอย่าง NTP-style (วัด RTT ด้วย Stopwatch)
    /// เรียกทุก poll · คืน true ถ้าได้ตัวอย่างใหม่ · ถ้าต้องลองหลาย URL RTT จะสูงเองจึงไม่ถูกเลือกใช้
    /// </summary>
    public async Task<bool> ProbeTimeAsync(CancellationToken ct = default)
    {
        var t0 = ExamClock.Stamp();
        var r = await GetAsync("/api/exam/agent/time", 3, ct);
        var t1 = ExamClock.Stamp();
        if (!r.Ok || r.As<TimeDto>() is not { } dto || dto.ServerNowUtc == default) return false;
        ExamClock.AddSample(dto.ServerNowUtc, t0, t1);
        return true;
    }

    /// <summary>ดึงไฟล์ไบนารี (รูปโจทย์) - null ถ้าไม่สำเร็จ</summary>
    public async Task<byte[]?> GetBytesAsync(string path, CancellationToken ct = default)
    {
        List<string> urls;
        lock (_lock) urls = _urls.ToList();
        if (DebugBlocked) return null;
        foreach (var baseUrl in urls)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, baseUrl.TrimEnd('/') + path);
                req.Headers.TryAddWithoutValidation("X-Agent-Guid", ClientGuid);
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(15));
                using var resp = await _http.SendAsync(req, cts.Token);
                if (resp.IsSuccessStatusCode) return await resp.Content.ReadAsByteArrayAsync(cts.Token);
                if ((int)resp.StatusCode == 404) return null;
            }
            catch { /* ลอง URL ถัดไป */ }
        }
        return null;
    }
}
