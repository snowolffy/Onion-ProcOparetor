using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace OnionProcOparetor.AgentTray.Controls;

/// <summary>
/// การ์ดมุมขวาล่างใช้ร่วมกันระหว่าง "นักเรียนเข้าสู่ระบบอยู่" (ปกติ) และ "Staff session" (IsWarn = ส้ม) - P2-T2
/// ตัวการ์ดไม่ทำอะไรกับ Server/Agent เอง แค่โชว์ข้อมูลที่ host ใส่มา + ยิง event ปุ่ม (host คือ StudentCardWindow /
/// StaffSessionBadgeWindow) สถานะกาง/หุบเก็บในหน่วยความจำของ host เท่านั้น (disk freeze: ห้ามเขียนไฟล์/registry)
/// </summary>
public partial class SessionCard : UserControl
{
    public SessionCard()
    {
        InitializeComponent();
        IsWarn = false;
    }

    public event Action? FirstClicked;
    public event Action? SecondClicked;

    /// <summary>ยิงเมื่อกาง/หุบ - host ใช้ย้ายหน้าต่างให้ชิดขอบ</summary>
    public event Action? CollapsedChanged;

    private bool _isCollapsed;
    public bool IsCollapsed
    {
        get => _isCollapsed;
        set
        {
            _isCollapsed = value;
            ExpandedView.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            CollapsedView.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            CollapsedChanged?.Invoke();
        }
    }

    private bool _isWarn;
    /// <summary>true = การ์ดสีส้ม (Staff session) ใช้ token เตือนของธีม</summary>
    public bool IsWarn
    {
        get => _isWarn;
        set
        {
            _isWarn = value;
            var style = (Style)FindResource(value ? "SessionCardBorderWarn" : "SessionCardBorder");
            ExpandedView.Style = style;
            CollapsedView.Style = style;
            var primary = value ? "Brush.Status.WarningText" : "Brush.Text.Primary";
            var secondary = value ? "Brush.Status.WarningText" : "Brush.Text.Secondary";
            NameText.SetResourceReference(TextBlock.ForegroundProperty, primary);
            SubText.SetResourceReference(TextBlock.ForegroundProperty, secondary);
            NoteText.SetResourceReference(TextBlock.ForegroundProperty, secondary);
            HeadingText.SetResourceReference(TextBlock.ForegroundProperty, secondary);
            CollapsedText.SetResourceReference(TextBlock.ForegroundProperty, primary);
        }
    }

    public string Heading { set => HeadingText.Text = value; }
    public string DisplayName { set => NameText.Text = value; }
    public string Sub { set => SubText.Text = value; }
    public string CollapsedLabel { set => CollapsedText.Text = "‹ " + value; }

    public string? Note
    {
        set
        {
            NoteText.Text = value ?? string.Empty;
            NoteText.Visibility = string.IsNullOrWhiteSpace(value) ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    public void SetButtons(string first, string? second)
    {
        FirstButton.Content = first;
        SecondButton.Content = second;
        var hasSecond = second is not null;
        SecondButton.Visibility = hasSecond ? Visibility.Visible : Visibility.Collapsed;
        GapColumn.Width = hasSecond ? new GridLength(6) : new GridLength(0);
        SecondColumn.Width = hasSecond ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
    }

    public Button FirstButtonControl => FirstButton;
    public Button SecondButtonControl => SecondButton;

    private void CollapseButton_Click(object sender, RoutedEventArgs e) => IsCollapsed = true;
    private void CollapsedView_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) => IsCollapsed = false;
    private void FirstButton_Click(object sender, RoutedEventArgs e) => FirstClicked?.Invoke();
    private void SecondButton_Click(object sender, RoutedEventArgs e) => SecondClicked?.Invoke();
}
