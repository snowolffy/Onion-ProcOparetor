using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace OnionProcOparetor.UI.Controls;

/// <summary>
/// P2-U1: แถบสถานะการเชื่อมต่อ Agent ↔ Server ตาม wireframe st-conn - วางเต็มความกว้างที่ขอบล่างของจอ
/// เต็มจอทุกแบบ (ยกเว้นจอล็อก ซึ่งไม่มีแถบนี้)
///
/// - **ทั้งแถบเป็นปุ่ม** (ตัวมันเองเป็น Button) กดแล้วเปิดกล่องรายละเอียด (อ่านอย่างเดียว ไม่มีปุ่มตั้งค่า
///   กดนอกกล่องเพื่อปิด) · เนื้อหาใส่ผ่าน <see cref="Details"/> หรือเติมตอน <see cref="DetailsOpening"/>
/// - **กันกระพริบ:** เรียก <see cref="ReportConnected"/> ทุกครั้งที่สถานะจริงเปลี่ยน - "เชื่อมต่อแล้ว" ขึ้นทันที
///   แต่หลุดต้องนานเกิน <see cref="DisconnectDelay"/> (8 วินาที) ถึงจะเปลี่ยนเป็น "กำลังเชื่อมต่อ…"
///   หลุดไม่ถึง 8 วิ = แถบไม่เปลี่ยนเลย
/// - สถานะที่แสดงอยู่ดูได้ที่ <see cref="IsConnectedShown"/>
/// - LAN หรือ Tailscale ก็แสดง "เชื่อมต่อแล้ว" เหมือนกัน (ส่งเส้นทางไปแสดงใน Details แทน)
///
/// ใช้: <c>&lt;controls:ConnectionBar DockPanel.Dock="Bottom" x:Name="Conn"/&gt;</c> แล้วเรียก
/// <c>Conn.ReportConnected(true/false)</c> ตามข้อมูลจาก Agent
/// </summary>
public sealed class ConnectionBar : Button
{
    public static readonly DependencyProperty IsConnectedShownProperty = DependencyProperty.Register(
        nameof(IsConnectedShown), typeof(bool), typeof(ConnectionBar), new PropertyMetadata(false));
    public static readonly DependencyProperty ConnectedTextProperty = DependencyProperty.Register(
        nameof(ConnectedText), typeof(string), typeof(ConnectionBar), new PropertyMetadata("เชื่อมต่อ Server แล้ว"));
    public static readonly DependencyProperty ConnectingTextProperty = DependencyProperty.Register(
        nameof(ConnectingText), typeof(string), typeof(ConnectionBar), new PropertyMetadata("กำลังเชื่อมต่อ Server…"));
    public static readonly DependencyProperty DisconnectDelayProperty = DependencyProperty.Register(
        nameof(DisconnectDelay), typeof(TimeSpan), typeof(ConnectionBar), new PropertyMetadata(TimeSpan.FromSeconds(8)));

    private readonly DispatcherTimer _timer = new();
    private Popup? _popup;
    private DateTime _popupClosedAt = DateTime.MinValue;

    static ConnectionBar()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(ConnectionBar), new FrameworkPropertyMetadata(typeof(ConnectionBar)));
    }

    public ConnectionBar()
    {
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            IsConnectedShown = false;
        };
        // ยังไม่เคยรายงานอะไร = เริ่มที่ "กำลังเชื่อมต่อ" (ตรงกับจอ sign-in ตอนเปิดเครื่อง)
    }

    public bool IsConnectedShown { get => (bool)GetValue(IsConnectedShownProperty); private set => SetValue(IsConnectedShownProperty, value); }
    public string ConnectedText { get => (string)GetValue(ConnectedTextProperty); set => SetValue(ConnectedTextProperty, value); }
    public string ConnectingText { get => (string)GetValue(ConnectingTextProperty); set => SetValue(ConnectingTextProperty, value); }

    /// <summary>หลุดนานเท่านี้ถึงจะเปลี่ยนแถบ (ค่าเริ่มต้น 8 วินาที)</summary>
    public TimeSpan DisconnectDelay { get => (TimeSpan)GetValue(DisconnectDelayProperty); set => SetValue(DisconnectDelayProperty, value); }

    /// <summary>แถวรายละเอียดในกล่องที่กดแล้วเปิด (ป้าย → ค่า) เช่น Server / เส้นทาง / ติดต่อล่าสุด / เครื่อง / เวอร์ชัน</summary>
    public IList<KeyValuePair<string, string>> Details { get; set; } = new List<KeyValuePair<string, string>>();

    /// <summary>ยิงก่อนเปิดกล่องรายละเอียดทุกครั้ง - เติม/อัปเดต <see cref="Details"/> ตรงนี้ (เช่น "ติดต่อล่าสุด")</summary>
    public event EventHandler? DetailsOpening;

    /// <summary>รายงานสถานะจริงของการเชื่อมต่อ (เรียกกี่ครั้งก็ได้ · ต้องเรียกจาก UI thread)</summary>
    public void ReportConnected(bool connected)
    {
        if (connected)
        {
            _timer.Stop();
            IsConnectedShown = true;
            return;
        }

        if (!IsConnectedShown || _timer.IsEnabled)
        {
            return; // แสดง "กำลังเชื่อมต่อ" อยู่แล้ว หรือกำลังนับถอยหลังอยู่
        }

        if (DisconnectDelay <= TimeSpan.Zero)
        {
            IsConnectedShown = false;
            return;
        }

        _timer.Interval = DisconnectDelay;
        _timer.Start();
    }

    protected override void OnClick()
    {
        base.OnClick();
        // กดซ้ำตอนกล่องเปิดอยู่: Popup (StaysOpen=false) ปิดตัวเองตอน mouse-down ก่อน Click จะมา
        // จึงต้องกันไม่ให้เปิดซ้ำทันทีไม่งั้นกดปิดไม่ได้
        if ((DateTime.UtcNow - _popupClosedAt).TotalMilliseconds < 250)
        {
            return;
        }

        ShowDetails();
    }

    public void ShowDetails()
    {
        var card = CreateDetailsCard();

        if (_popup is not null)
        {
            _popup.IsOpen = false;
        }

        _popup = new Popup
        {
            PlacementTarget = this,
            Placement = PlacementMode.Top,
            StaysOpen = false,
            Child = card,
        };
        _popup.Closed += (_, _) => _popupClosedAt = DateTime.UtcNow;
        _popup.IsOpen = true;
    }

    /// <summary>สร้างการ์ดรายละเอียด (ยิง <see cref="DetailsOpening"/> ก่อน) - public เพื่อให้ทดสอบ/จับภาพได้</summary>
    public FrameworkElement CreateDetailsCard()
    {
        DetailsOpening?.Invoke(this, EventArgs.Empty);

        var grid = new Grid { MinWidth = 280 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var row = 0;
        foreach (var kv in Details)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Text = kv.Key, FontSize = 12, Margin = new Thickness(0, 3, 24, 3) };
            label.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text.Secondary");
            var value = new TextBlock
            {
                Text = kv.Value, FontSize = 12, TextWrapping = TextWrapping.Wrap,
                HorizontalAlignment = HorizontalAlignment.Right, TextAlignment = TextAlignment.Right,
                Margin = new Thickness(0, 3, 0, 3),
            };
            value.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text.Primary");
            Grid.SetRow(label, row);
            Grid.SetRow(value, row);
            Grid.SetColumn(value, 1);
            grid.Children.Add(label);
            grid.Children.Add(value);
            row++;
        }

        var hint = new TextBlock { Text = "อ่านอย่างเดียว · กดนอกกล่องเพื่อปิด", FontSize = 11, Margin = new Thickness(0, 10, 0, 0) };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text.Secondary");

        var stack = new StackPanel();
        var title = new TextBlock { Text = IsConnectedShown ? ConnectedText : ConnectingText, FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) };
        title.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text.Primary");
        stack.Children.Add(title);
        stack.Children.Add(grid);
        stack.Children.Add(hint);

        var card = new Border { Padding = new Thickness(16), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Child = stack, Margin = new Thickness(8), SnapsToDevicePixels = true };
        card.SetResourceReference(Border.BackgroundProperty, "Brush.Background.Card");
        card.SetResourceReference(Border.BorderBrushProperty, "Brush.Border.Default");
        return card;
    }
}
