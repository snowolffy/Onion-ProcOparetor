using System.Diagnostics;
using System.Windows.Threading;
using Microsoft.Extensions.Configuration;
using OnionProcOparetor.UI.Controls;

namespace OnionProcOparetor.AgentTray.Services;

/// <summary>
/// ป้อนสถานะให้ ConnectionBar (P2-T2 / wireframe st-conn) จาก Agent local API /status ทุก 5 วินาที:
/// เชื่อมต่อ = Agent ตอบ + LastPollSucceeded · คุยกับ Agent ไม่ได้ก็นับว่า "กำลังเชื่อมต่อ…" เหมือนกัน
/// (หน่วงกันกระพริบ 8 วินาทีอยู่ใน ConnectionBar เอง) · LAN/Tailscale ขึ้น "เชื่อมต่อแล้ว" เหมือนกัน
/// เส้นทางไปอยู่ในรายละเอียดที่กดแถบแล้วเห็น · ไม่เขียนอะไรลงดิสก์ (disk freeze)
/// </summary>
public sealed class ConnectionBarFeeder
{
    /// <summary>โหมดตรวจ UI (--ui-preview) เท่านั้น - บังคับสถานะแทนการ poll Agent จริง (null = poll ตามปกติ)</summary>
    public static bool? PreviewOverride { get; set; }

    private readonly ConnectionBar _bar;
    private readonly ClientApiClient _apiClient;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly string _serverUrl;
    private readonly string? _fallbackUrl;
    private Models.ClientStatusDto? _lastStatus;

    public ConnectionBarFeeder(ConnectionBar bar, ClientApiClient apiClient)
    {
        _bar = bar;
        _apiClient = apiClient;

        var config = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true)
            .Build();
        _serverUrl = config["ServerSettings:BaseUrl"] ?? "http://localhost:8787";
        _fallbackUrl = config["ServerSettings:FallbackBaseUrl"];

        _bar.DetailsOpening += (_, _) => FillDetails();
        _timer.Tick += async (_, _) => await PollAsync();
        _timer.Start();
        _ = PollAsync();
    }

    public void Stop() => _timer.Stop();

    private async Task PollAsync()
    {
        if (PreviewOverride is { } forced)
        {
            _lastStatus = forced ? new Models.ClientStatusDto { MachineName = Environment.MachineName, LastPollSucceeded = true, LastPollAt = DateTime.UtcNow } : null;
            _bar.ReportConnected(forced);
            return;
        }

        var status = await _apiClient.GetStatusAsync();
        _lastStatus = status;
        _bar.ReportConnected(status is { LastPollSucceeded: true });
    }

    private void FillDetails()
    {
        var s = _lastStatus;
        var url = s is { UsingFallback: true } && !string.IsNullOrWhiteSpace(_fallbackUrl) ? _fallbackUrl : _serverUrl;
        var server = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Authority : url;

        string lastContact;
        if (s?.LastPollAt is { } at)
        {
            var secs = Math.Max(0, (int)(DateTime.UtcNow - at.ToUniversalTime()).TotalSeconds);
            lastContact = secs < 60 ? $"{secs} วินาทีที่แล้ว" : $"{secs / 60} นาทีที่แล้ว";
        }
        else
        {
            lastContact = "ยังไม่เคยติดต่อ";
        }

        string version;
        try
        {
            version = FileVersionInfo.GetVersionInfo(Environment.ProcessPath ?? string.Empty).FileVersion ?? "-";
        }
        catch
        {
            version = "-";
        }

        _bar.Details = new List<KeyValuePair<string, string>>
        {
            new("Server", server),
            new("เส้นทาง", s is null ? "-" : s.UsingFallback ? "Tailscale (สำรอง)" : "เครือข่ายโรงเรียน (LAN)"),
            new("ติดต่อล่าสุด", lastContact),
            new("เครื่อง", string.IsNullOrWhiteSpace(s?.MachineName) ? Environment.MachineName : s!.MachineName),
            new("เวอร์ชัน", version),
        };
    }
}
