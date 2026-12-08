using Microsoft.Extensions.Options;

namespace OnionProcOparetor.Agent.Services;

/// <summary>
/// state "กำลังชี้ไป Server URL ไหน" ของทั้ง Agent (singleton ตัวเดียว) - ServerClient เป็น transient
/// (AddHttpClient) จึงหลาย instance ต้องอ่าน/เขียนที่เดียวกัน ไม่งั้น Worker สลับไป Tailscale fallback
/// แล้วส่วนอื่นยังชี้ LAN (บั๊ก pilot 2026-11-10) · ห้ามกลับไป mutate HttpClient.BaseAddress (ดู ServerClient)
/// </summary>
public class ServerEndpointState
{
    // เก็บ URL กับ flag เป็น record เดียวเพื่อให้อ่านได้คู่กันเสมอ ไม่เห็นค่าครึ่งๆ กลางๆ ตอนสลับ
    private sealed record Snapshot(string BaseUrl, bool IsFallback);

    private volatile Snapshot _current;

    public ServerEndpointState(IOptions<ServerSettings> settings)
    {
        _current = new Snapshot(settings.Value.BaseUrl, false);
    }

    public string ActiveBaseUrl => _current.BaseUrl;
    public bool IsUsingFallback => _current.IsFallback;

    public void SwitchTo(string baseUrl, bool isFallback) => _current = new Snapshot(baseUrl, isFallback);

    /// <summary>
    /// สถานะเส้นทางสำรอง Tailscale ที่ TailscaleHealthService ตรวจได้ล่าสุด: "ok" / "notready" / null (ยังไม่ตรวจ
    /// หรือไม่ได้ใช้ Tailscale) - แนบไปกับทุก poll ให้ Server เก็บไว้โชว์ในหน้าเครื่อง (in-memory ฝั่ง Server
    /// ไม่เขียนดิสก์ฝั่ง client ตามกฎ disk freeze)
    /// </summary>
    public volatile string? TailscaleStatus;
}

/// <summary>
/// บังคับ timeout 10 วิ กับ call ทั่วไปของ ServerClient (poll/log/ยกมือ ฯลฯ) แต่ปล่อยให้ดาวน์โหลดไฟล์แจก
/// (.../content) และอัปโหลดไฟล์เก็บ (.../upload) ใช้ได้ถึง 5 นาที เพราะบน Tailscale ไฟล์ใหญ่ช้า
/// </summary>
public class ServerRequestTimeoutHandler : DelegatingHandler
{
    public static readonly TimeSpan ShortTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan LongTimeout = TimeSpan.FromMinutes(5);

    public static bool IsLongTransfer(Uri? uri)
    {
        var path = uri?.AbsolutePath ?? string.Empty;
        return path.EndsWith("/content", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith("/upload", StringComparison.OrdinalIgnoreCase);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (IsLongTransfer(request.RequestUri))
        {
            return await base.SendAsync(request, cancellationToken);
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(ShortTimeout);
        try
        {
            return await base.SendAsync(request, cts.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // timeout ของเรา ไม่ใช่ caller ยกเลิก - ทำให้เหมือน HttpClient timeout ปกติ (caller จับอยู่แล้ว)
            throw new TaskCanceledException("Server request timed out", null, cts.Token);
        }
    }
}
