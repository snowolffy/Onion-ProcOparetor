using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OnionProcOparetor.UI.Controls;
using OnionProcOparetor.UI.Services;

namespace OnionProcOparetor.ExamShell.Views;

/// <summary>หน้ารอเริ่มสอบ + ระบุตัว (ดู LobbyView.xaml) - ไม่รู้จัก Server: host ฟัง event แล้วสั่ง ShowXxx()</summary>
public partial class LobbyView : UserControl
{
    public LobbyView()
    {
        InitializeComponent();
        LoginFormControl.ShowStaffSessionLink = false;
        LoginFormControl.ShowEmergencyLink = false;
    }

    /// <summary>ขยายการ์ดตามตัวคูณจอ (ShellWindow คำนวณ) · LayoutTransform = เนื้อหาใหญ่ขึ้นจริง ไม่เบลอ</summary>
    public void ApplyScale(double s) => CardBorder.LayoutTransform = new ScaleTransform(s, s);

    public StudentLoginForm LoginForm => LoginFormControl;

    /// <summary>กดยืนยันข้อมูล Guest (ชื่อ, โรงเรียน, เลขที่นั่ง)</summary>
    public event Action<string, string, string>? GuestSubmitted;
    public event Action? RaiseHandRequested;

    public ExamHeader HeaderBar => Header;

    public void SetNotice(string? text)
    {
        NoticeBorder.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        NoticeText.Text = text;
    }

    /// <summary>บรรทัดล่างสุดของจอ (เช่น "ติดต่อ Server ไม่ได้ กำลังลองใหม่") - ว่าง = ซ่อน</summary>
    public void SetFooter(string? text) => FooterText.Text = text ?? "";

    private void ShowOnly(UIElement panel)
    {
        var changed = panel.Visibility != Visibility.Visible;
        foreach (var p in new UIElement[] { StatusPanel, LoginPanel, GuestPanel, WaitPanel })
            p.Visibility = p == panel ? Visibility.Visible : Visibility.Collapsed;
        if (changed) Motion.FadeIn(panel);   // เปลี่ยนการ์ดแบบ fade (P2-E3)
    }

    public void ShowStatus(string title, string? detail = null)
    {
        StatusTitle.Text = title;
        StatusDetail.Text = detail ?? "";
        StatusDetail.Visibility = string.IsNullOrEmpty(detail) ? Visibility.Collapsed : Visibility.Visible;
        ShowOnly(StatusPanel);
    }

    public bool IsLoginShown => LoginPanel.Visibility == Visibility.Visible;
    public bool IsGuestShown => GuestPanel.Visibility == Visibility.Visible;

    // focus/รีเซ็ตเฉพาะตอน "เปลี่ยนเข้าหน้านั้น" (host เรียกซ้ำทุกรอบ poll ได้โดยไม่ดึง focus กลับช่องแรก/ไม่ปลดปุ่มที่ busy)
    public void ShowLogin()
    {
        if (IsLoginShown) return;
        LoginFormControl.IsBusy = false;
        ShowOnly(LoginPanel);
        LoginFormControl.Focus();
    }

    public void ShowGuest()
    {
        if (IsGuestShown) return;
        GuestButton.IsEnabled = true;
        ShowOnly(GuestPanel);
        GuestName.Focus();
    }

    public void SetGuestBusy(bool busy) => GuestButton.IsEnabled = !busy;

    public void SetGuestValues(string name, string school, string seat)
    {
        GuestName.Text = name;
        GuestSchool.Text = school;
        GuestSeat.Text = seat;
    }

    public void ShowWaiting(string name, string? sub, int questionCount, int minutes, bool noBacktrack, bool resumed)
    {
        WaitTitle.Text = "รอครูเริ่มการสอบ";
        WaitGreeting.Text = string.IsNullOrWhiteSpace(sub) ? name : $"{name} · {sub}";
        WaitBullets.Children.Clear();
        AddBullet($"มี {questionCount} ข้อ" + (minutes > 0 ? $" · {minutes} นาที" : "") + (resumed ? " · กลับเข้าห้องสอบแล้ว" : ""));
        if (noBacktrack) AddBullet("ทำทีละข้อ ย้อนกลับไม่ได้");
        ShowOnly(WaitPanel);
    }

    private void AddBullet(string text) =>
        WaitBullets.Children.Add(new TextBlock { Text = text, FontSize = 15, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 0, 0, 4), TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("Brush.Text.Primary"), Opacity = 0.82 });

    private void GuestButton_Click(object sender, RoutedEventArgs e) =>
        GuestSubmitted?.Invoke(GuestName.Text.Trim(), GuestSchool.Text.Trim(), GuestSeat.Text.Trim());

    private void HandButton_Click(object sender, RoutedEventArgs e) => RaiseHandRequested?.Invoke();
}
