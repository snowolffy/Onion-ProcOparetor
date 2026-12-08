using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using OnionProcOparetor.AgentTray.Services;
using OnionProcOparetor.UI.Services;

namespace OnionProcOparetor.AgentTray;

/// <summary>
/// การ์ดมุมขวาล่าง "Staff session · ครู · เวลาที่เหลือ · [จบ Staff session]" (WP3-3, 2026-10-31 · P2-T2 ทำใหม่เป็นการ์ดส้มแบบเดียวกับนักเรียน)
///
/// นับถอยหลังด้วยนาฬิกาตัวเอง จาก expiresAtUtc ที่ ClientApiClient ขอมาตอน login (ClientApiClient.StaffSessionExpiresAtUtc)
/// เป็นแค่ "ตัวเลขที่โชว์" เท่านั้น ไม่ใช่ตัวตัดสินว่า bypass หมดอายุจริงไหม (Agent/BypassCoordinator ตัดสินจริงฝั่งนั้น)
/// </summary>
public partial class StaffSessionBadgeWindow : Window
{
    // สถานะหุบอยู่ในหน่วยความจำเท่านั้น (disk freeze)
    private static bool _collapsed;

    private readonly ClientApiClient _apiClient;
    private readonly DispatcherTimer _tickTimer;
    private readonly DateTime? _expiresAtUtc;
    private bool _allowClose;

    /// <summary>ยิงตอนกด "จบ" แล้ว bypass ปิดสำเร็จจริง - App.xaml.cs ฟังไว้เปิดจอล็อกอินนักเรียนกลับมา (ถ้า requireLogin ยังเปิดอยู่)</summary>
    public event Action? SessionEnded;

    public StaffSessionBadgeWindow(ClientApiClient apiClient)
    {
        InitializeComponent();
        _apiClient = apiClient;
        _expiresAtUtc = apiClient.StaffSessionExpiresAtUtc;

        Card.IsWarn = true;
        Card.Heading = "Staff session";
        Card.Note = "ปิดการบังคับใช้กฎบนเครื่องนี้อยู่";
        Card.SetButtons("จบ Staff session", null);
        Card.FirstClicked += EndSession;
        Card.IsCollapsed = _collapsed;
        Card.CollapsedChanged += () => _collapsed = Card.IsCollapsed;

        RefreshInfoText();
        _tickTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _tickTimer.Tick += (_, _) => RefreshInfoText();
        _tickTimer.Start();

        CardPlacement.Attach(this, Card);
        WindowFade.Attach(this);
    }

    private void RefreshInfoText()
    {
        var username = _apiClient.StaffSessionDisplayName ?? _apiClient.StaffSessionUsername ?? "ครู";
        Card.DisplayName = username;

        if (_expiresAtUtc is { } expiry)
        {
            var remaining = expiry - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                Card.Sub = "หมดเวลาแล้ว";
                Card.CollapsedLabel = "Staff หมดเวลา";
                return;
            }

            var minutes = Math.Max(0, (int)Math.Floor(remaining.TotalMinutes));
            var seconds = Math.Max(0, remaining.Seconds);
            Card.Sub = $"เหลือ {minutes}:{seconds:D2}";
            Card.CollapsedLabel = $"Staff {minutes}:{seconds:D2}";
        }
        else
        {
            Card.Sub = string.Empty;
            Card.CollapsedLabel = "Staff";
        }
    }

    private async void EndSession()
    {
        Card.FirstButtonControl.IsEnabled = false;
        await _apiClient.SetBypassAsync(false);
        _apiClient.ClearStaffSessionInfo();
        ForceClose();
        SessionEnded?.Invoke();
    }

    /// <summary>เรียกจาก App.xaml.cs เท่านั้น (กด "จบ" เอง หรือ Exit Tray/cleanup ตอน bypass ถูกปิดจากที่อื่น เช่น หมดอายุอัตโนมัติฝั่ง Agent) - ทางเดียวที่ปิดหน้าต่างนี้ได้จริง</summary>
    public void ForceClose()
    {
        _allowClose = true;
        _tickTimer.Stop();
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            // "ซ่อนไม่ได้" ตาม wireframe - ต้องกด "จบ" จริง
            e.Cancel = true;
            return;
        }

        base.OnClosing(e);
    }
}
