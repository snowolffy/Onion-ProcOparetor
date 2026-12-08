using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace OnionProcOparetor.UI.Controls;

public enum DialogButtonRole
{
    /// <summary>ปุ่มรอง (ยกเลิก/ปิด) - ชิดกันทางซ้ายของปุ่มหลัก</summary>
    Secondary,
    /// <summary>ปุ่มหลัก - ขวาสุดเสมอ</summary>
    Primary,
    /// <summary>ปุ่มอันตราย (ลบ/รีเซ็ต) - แยกซ้ายสุด</summary>
    Danger,
    /// <summary>ปุ่มชิดซ้ายแบบไม่อันตราย (เช่น "ล้างค่า", "ช่วยเหลือ") - อยู่ซ้ายสุดเหมือน Danger แต่ใช้สไตล์ปุ่มรอง</summary>
    Leading,
}

/// <summary>
/// P2-U1: โครงหน้าต่างย่อย/dialog มาตรฐาน = หัว (Title + Subtitle) + เนื้อหา + แถบปุ่มชิดล่างขวา
/// ตาม wireframe con-dialogs / con-dialogs-2
///
/// วิธีใช้ (XAML):
/// <code>
/// &lt;controls:DialogShell Title="รีเซ็ตรหัสผ่าน" Subtitle="teacher01"&gt;
///     ...เนื้อหา (ฟอร์ม)...
///     &lt;controls:DialogShell.Buttons&gt;
///         &lt;Button Content="ลบบัญชี" controls:DialogShell.Role="Danger"/&gt;
///         &lt;Button Content="ล้างค่า" controls:DialogShell.Role="Leading"/&gt;  (ชิดซ้ายแบบไม่อันตราย)
///         &lt;Button Content="ยกเลิก" controls:DialogShell.Role="Secondary" IsCancel="True"/&gt;
///         &lt;Button Content="บันทึก" controls:DialogShell.Role="Primary" IsDefault="True"
///                 controls:DialogShell.CloseWithResult="True"/&gt;
///     &lt;/controls:DialogShell.Buttons&gt;
/// &lt;/controls:DialogShell&gt;
/// </code>
/// - จัดตำแหน่งปุ่มตาม <see cref="RoleProperty"/> ไม่ใช่ลำดับที่เขียน · ปุ่มที่ไม่ได้ตั้ง Style จะได้
///   ButtonPrimary/ButtonSecondary/ButtonDanger ตาม Role ให้เอง
/// - ขนาดตามเนื้อหา: ใส่เป็น Content ของ Window ที่ SizeToContent="WidthAndHeight" (หรือใช้
///   <see cref="ShowDialog"/>) · กว้างอยู่ระหว่าง <see cref="MinWidth"/> (360) ถึง <see cref="MaxWidth"/> (560)
///   เนื้อหาสูงเกินจอจะเลื่อนในตัว (ต้องให้ Window มี MaxHeight - ShowDialog ตั้งให้แล้ว)
/// - <see cref="CloseWithResult"/> บนปุ่ม = กดแล้วปิด Window ที่ครอบอยู่พร้อม DialogResult นั้น
/// - ใช้ใน DialogHost ได้ด้วย: ตั้ง <see cref="ShowFrame"/>=true ให้มีกรอบการ์ดของตัวเอง
/// </summary>
public class DialogShell : ContentControl
{
    public static readonly DependencyProperty RoleProperty = DependencyProperty.RegisterAttached(
        "Role", typeof(DialogButtonRole), typeof(DialogShell),
        new PropertyMetadata(DialogButtonRole.Secondary));

    public static DialogButtonRole GetRole(DependencyObject d) => (DialogButtonRole)d.GetValue(RoleProperty);
    public static void SetRole(DependencyObject d, DialogButtonRole value) => d.SetValue(RoleProperty, value);

    /// <summary>ติดกับปุ่ม: กดแล้วปิดหน้าต่างพร้อม DialogResult ค่านี้ (null = ไม่ทำอะไร)</summary>
    public static readonly DependencyProperty CloseWithResultProperty = DependencyProperty.RegisterAttached(
        "CloseWithResult", typeof(bool?), typeof(DialogShell), new PropertyMetadata(null));

    public static bool? GetCloseWithResult(DependencyObject d) => (bool?)d.GetValue(CloseWithResultProperty);
    public static void SetCloseWithResult(DependencyObject d, bool? value) => d.SetValue(CloseWithResultProperty, value);

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(DialogShell), new PropertyMetadata("", (d, _) => ((DialogShell)d).UpdateHeader()));

    public static readonly DependencyProperty SubtitleProperty = DependencyProperty.Register(
        nameof(Subtitle), typeof(string), typeof(DialogShell), new PropertyMetadata("", (d, _) => ((DialogShell)d).UpdateHeader()));

    public static readonly DependencyProperty ShowFrameProperty = DependencyProperty.Register(
        nameof(ShowFrame), typeof(bool), typeof(DialogShell), new PropertyMetadata(false));

    /// <summary>
    /// การเลื่อนแนวตั้งของเนื้อหา · Auto (ค่าเริ่มต้น) = เลื่อนเมื่อสูงเกิน · Disabled = เนื้อหาได้ความสูงเท่าที่เหลือ
    /// (ใช้เมื่อเนื้อหามีตาราง/แผงที่ต้องยืดเต็ม เช่น Grid แถว "*" หรือ DataGrid - ใน ScrollViewer แบบ Auto
    /// แถว "*" จะยุบเหลือแค่ขนาดเนื้อหา) · ต้องให้ DialogShell มีความสูงที่แน่นอน (ตั้ง Height หรืออยู่ใน Window ที่ยืดได้)
    /// </summary>
    public static readonly DependencyProperty BodyScrollProperty = DependencyProperty.Register(
        nameof(BodyScroll), typeof(ScrollBarVisibility), typeof(DialogShell), new PropertyMetadata(ScrollBarVisibility.Auto));

    public static readonly DependencyProperty HasHeaderProperty = DependencyProperty.Register(
        nameof(HasHeader), typeof(bool), typeof(DialogShell), new PropertyMetadata(false));

    public static readonly DependencyProperty HasButtonsProperty = DependencyProperty.Register(
        nameof(HasButtons), typeof(bool), typeof(DialogShell), new PropertyMetadata(false));

    private StackPanel? _danger;
    private StackPanel? _actions;

    static DialogShell()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(DialogShell), new FrameworkPropertyMetadata(typeof(DialogShell)));
        MinWidthProperty.OverrideMetadata(typeof(DialogShell), new FrameworkPropertyMetadata(360.0));
        MaxWidthProperty.OverrideMetadata(typeof(DialogShell), new FrameworkPropertyMetadata(560.0));
    }

    public DialogShell()
    {
        Buttons.CollectionChanged += OnButtonsChanged;
        AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnAnyButtonClick));
    }

    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string Subtitle { get => (string)GetValue(SubtitleProperty); set => SetValue(SubtitleProperty, value); }

    /// <summary>วาดกรอบ+มุมโค้งของตัวเอง (ใช้ตอนอยู่ใน DialogHost · ใน Window ไม่ต้อง)</summary>
    public bool ShowFrame { get => (bool)GetValue(ShowFrameProperty); set => SetValue(ShowFrameProperty, value); }

    public ScrollBarVisibility BodyScroll { get => (ScrollBarVisibility)GetValue(BodyScrollProperty); set => SetValue(BodyScrollProperty, value); }

    public bool HasHeader { get => (bool)GetValue(HasHeaderProperty); private set => SetValue(HasHeaderProperty, value); }
    public bool HasButtons { get => (bool)GetValue(HasButtonsProperty); private set => SetValue(HasButtonsProperty, value); }

    /// <summary>ปุ่มทั้งหมดของแถบล่าง (จัดตำแหน่งตาม <see cref="RoleProperty"/>)</summary>
    public ObservableCollection<UIElement> Buttons { get; } = new();

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _danger = GetTemplateChild("PART_Danger") as StackPanel;
        _actions = GetTemplateChild("PART_Actions") as StackPanel;
        RebuildButtons();
        UpdateHeader();
    }

    private void UpdateHeader() => HasHeader = !string.IsNullOrEmpty(Title) || !string.IsNullOrEmpty(Subtitle);

    private void OnButtonsChanged(object? sender, NotifyCollectionChangedEventArgs e) => RebuildButtons();

    private void RebuildButtons()
    {
        HasButtons = Buttons.Count > 0;
        if (_danger is null || _actions is null)
        {
            return;
        }

        _danger.Children.Clear();
        _actions.Children.Clear();

        // รอง ก่อน หลัก: ปุ่มหลักอยู่ขวาสุด ปุ่มรองชิดกันทางซ้ายของมัน
        foreach (var role in new[] { DialogButtonRole.Danger, DialogButtonRole.Leading, DialogButtonRole.Secondary, DialogButtonRole.Primary })
        {
            foreach (var b in Buttons)
            {
                if (GetRole(b) != role)
                {
                    continue;
                }

                // ReadLocalValue ไม่ใช่ fe.Style - Style จะคืน implicit style (Fluent) ไม่เป็น null เสมอ
                if (b is FrameworkElement fe && fe.ReadLocalValue(StyleProperty) == DependencyProperty.UnsetValue)
                {
                    var key = role switch
                    {
                        DialogButtonRole.Primary => "ButtonPrimary",
                        DialogButtonRole.Danger => "ButtonDanger",
                        _ => "ButtonSecondary",
                    };
                    if (TryFindResource(key) is Style style)
                    {
                        fe.Style = style;
                    }
                }

                // Danger/Leading อยู่กลุ่มซ้ายสุด (Danger ก่อน Leading) · Secondary/Primary อยู่ขวา
                var panel = role is DialogButtonRole.Danger or DialogButtonRole.Leading ? _danger : _actions;
                if (b is FrameworkElement el)
                {
                    el.Margin = new Thickness(panel.Children.Count == 0 ? 0 : 8, 0, 0, 0);
                    el.MinWidth = Math.Max(el.MinWidth, 80);
                    el.VerticalAlignment = VerticalAlignment.Center;
                }

                panel.Children.Add(b);
            }
        }
    }

    private void OnAnyButtonClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject src || GetCloseWithResult(src) is not { } result)
        {
            return;
        }

        var window = Window.GetWindow(this);
        if (window is null)
        {
            return;
        }

        try
        {
            window.DialogResult = result;
        }
        catch (InvalidOperationException)
        {
            // ไม่ได้เปิดด้วย ShowDialog() - ปิดเฉยๆ
            window.Close();
        }
    }

    /// <summary>
    /// เปิดเป็น dialog modal: สร้าง Window สไตล์ AppDialogWindow (แถบหัวเข้มของเรา) ขนาดตามเนื้อหา
    /// หัวหน้าต่าง = <see cref="Title"/> · คืนค่า DialogResult
    /// </summary>
    public bool? ShowDialog(Window? owner = null)
    {
        var win = new Window
        {
            Title = Title,
            Content = this,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Owner = owner,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            MaxHeight = SystemParameters.WorkArea.Height - 40,
        };
        if (Application.Current?.TryFindResource("AppDialogWindow") is Style s)
        {
            win.Style = s;
        }

        return win.ShowDialog();
    }
}
