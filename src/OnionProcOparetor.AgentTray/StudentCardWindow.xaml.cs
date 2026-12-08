using System.ComponentModel;
using System.Windows;
using OnionProcOparetor.AgentTray.Services;
using OnionProcOparetor.UI.Services;

namespace OnionProcOparetor.AgentTray;

/// <summary>การ์ดนักเรียนมุมขวาล่าง (P2-T2) - ดู doc ใน .xaml · ปิดได้ทางเดียวคือ ForceClose() จาก App.xaml.cs ตอน logout</summary>
public partial class StudentCardWindow : Window
{
    private bool _allowClose;

    /// <summary>ยิงตอนกด "ยกมือ" - App.xaml.cs เปิดหน้าต่างยกมือเดิม</summary>
    public event Action? RaiseHandRequested;

    /// <summary>ยิงตอนกด "ออกจากระบบ"</summary>
    public event Action? LogoutRequested;

    public StudentCardWindow(string fullName, string studentCode, string className, bool showRaiseHand, Func<double>? bottomOffset = null)
    {
        InitializeComponent();
        Card.Heading = "เข้าสู่ระบบอยู่";
        Card.DisplayName = fullName;
        Card.Sub = string.IsNullOrWhiteSpace(className) ? studentCode : $"{studentCode} · {className}";
        Card.CollapsedLabel = fullName;
        Card.SetButtons(showRaiseHand ? "ยกมือ" : "ออกจากระบบ", showRaiseHand ? "ออกจากระบบ" : null);
        Card.FirstClicked += () => { if (showRaiseHand) RaiseHandRequested?.Invoke(); else LogoutRequested?.Invoke(); };
        Card.SecondClicked += () => LogoutRequested?.Invoke();
        // P3-C1: ล็อกอินใหม่ทุกครั้ง (ทุกบัญชี) การ์ดกางเต็มเสมอ - ไม่จำสถานะหุบข้ามการล็อกอิน
        Card.IsCollapsed = false;

        CardPlacement.Attach(this, Card, bottomOffset);
        WindowFade.Attach(this);
    }

    public void ForceClose()
    {
        _allowClose = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            return;
        }

        base.OnClosing(e);
    }
}
