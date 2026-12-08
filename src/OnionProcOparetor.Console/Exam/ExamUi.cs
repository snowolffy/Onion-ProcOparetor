using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OnionProcOparetor.Console.Services;

namespace OnionProcOparetor.Console.Exam;

/// <summary>
/// ชุดตัวช่วยสร้าง UI ของหน้าสอบ (M1-4, 2026-11-11) - หน้าสอบทั้งหมดสร้างใน code ด้วยสไตล์/สี token ของธีมเดิม
/// (SetResourceReference ตามธีมสว่าง/มืดได้) ไม่มี XAML ใหม่ เพื่อให้หน้าที่ฟอร์มเยอะ (ชุดสอบ/โจทย์) เขียนสั้น
/// </summary>
internal static class Ui
{
    public static T WithStyle<T>(this T el, string key) where T : FrameworkElement
    {
        el.SetResourceReference(FrameworkElement.StyleProperty, key);
        return el;
    }

    public static TextBlock Text(string text, string? style = "Body", double top = 0, double bottom = 0, bool bold = false, bool secondary = false)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, top, 0, bottom) };
        if (style is not null) t.WithStyle(style);
        else t.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text.Primary");
        if (bold) t.FontWeight = FontWeights.SemiBold;
        if (secondary) t.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text.Secondary");
        return t;
    }

    /// <summary>ข้อความที่อาจมีสูตร LaTeX ($..$ / $$..$$) · ไม่มี $ = TextBlock ปกติ · LaTeX ผิดรูปแสดงข้อความดิบพร้อมเส้นแดง</summary>
    public static FrameworkElement MathText(string text, double bottom = 0, bool bold = false, bool secondary = false, double fontSize = 13)
    {
        if (!OnionProcOparetor.MathText.MathSegmenter.ContainsMath(text)) return Text(text, "Body", bottom: bottom, bold: bold, secondary: secondary);
        var m = new OnionProcOparetor.MathText.MathTextBlock { Text = text, FontSize = fontSize, ShowErrors = true, Margin = new Thickness(0, 0, 0, bottom) };
        m.SetResourceReference(OnionProcOparetor.MathText.MathTextBlock.ForegroundProperty, secondary ? "Brush.Text.Secondary" : "Brush.Text.Primary");
        if (bold) m.FontWeight = FontWeights.SemiBold;
        return m;
    }

    public static TextBlock Heading(string text) => Text(text, "Heading2");

    public static TextBlock Caption(string text, double top = 0, double bottom = 0) => Text(text, "Caption", top, bottom);

    public static TextBlock Label(string text, double top = 8) => Text(text, "Label", top, 4);

    public static Button Btn(string text, Action click, bool primary = false, bool danger = false, double left = 0)
    {
        var b = new Button { Content = text, Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(left, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        b.WithStyle(danger ? "ButtonDanger" : primary ? "ButtonPrimary" : "ButtonSecondary");
        b.Click += (_, _) => click();
        return b;
    }

    public static TextBox Input(string text = "", double width = double.NaN, string? placeholder = null, bool multiline = false, double height = double.NaN)
    {
        var t = new TextBox { Text = text, Padding = new Thickness(8, 6, 8, 6), MinHeight = 32 };
        t.WithStyle(placeholder is null ? "RoundedTextBox" : "PlaceholderTextBox");
        if (placeholder is not null) t.Tag = placeholder;
        if (!double.IsNaN(width)) t.Width = width;
        if (multiline)
        {
            t.AcceptsReturn = true;
            t.TextWrapping = TextWrapping.Wrap;
            t.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            t.VerticalContentAlignment = VerticalAlignment.Top;
            t.Height = double.IsNaN(height) ? 80 : height;
        }
        return t;
    }

    public static ComboBox Combo(IEnumerable<object> items, object? selected = null, double width = double.NaN, string? display = null)
    {
        var c = new ComboBox { MinHeight = 32, Padding = new Thickness(8, 4, 8, 4) };
        if (display is not null) c.DisplayMemberPath = display;
        foreach (var i in items) c.Items.Add(i);
        if (!double.IsNaN(width)) c.Width = width;
        if (selected is not null) c.SelectedItem = selected;
        else if (c.Items.Count > 0) c.SelectedIndex = 0;
        return c;
    }

    public static CheckBox Check(string text, bool value = false, double bottom = 6)
    {
        return new CheckBox { Content = text, IsChecked = value, Margin = new Thickness(0, 0, 0, bottom), VerticalContentAlignment = VerticalAlignment.Center };
    }

    public static RadioButton Radio(string text, string group, bool value = false) =>
        new() { Content = text, GroupName = group, IsChecked = value, Margin = new Thickness(0, 0, 0, 6) };

    public static Border Section(string title, params UIElement[] children)
    {
        var sp = new StackPanel();
        if (title.Length > 0) sp.Children.Add(Text(title, "Body", bottom: 8, bold: true));
        foreach (var c in children) sp.Children.Add(c);
        var b = new Border { Padding = new Thickness(14), Margin = new Thickness(0, 0, 0, 12), Child = sp };
        b.WithStyle("CardFill");
        return b;
    }

    public static StackPanel Row(params UIElement[] children)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        foreach (var c in children)
        {
            if (c is FrameworkElement fe && fe.VerticalAlignment == VerticalAlignment.Stretch) fe.VerticalAlignment = VerticalAlignment.Center;
            sp.Children.Add(c);
        }
        return sp;
    }

    public static T Margin<T>(this T el, double l, double t = 0, double r = 0, double b = 0) where T : FrameworkElement
    {
        el.Margin = new Thickness(l, t, r, b);
        return el;
    }

    public static Border Pill(string text, string background = "Brush.Background.Sunken", string foreground = "Brush.Text.Primary")
    {
        var tb = new TextBlock { Text = text, FontSize = 11, Margin = new Thickness(8, 2, 8, 2) };
        tb.SetResourceReference(TextBlock.ForegroundProperty, foreground);
        var b = new Border { CornerRadius = new CornerRadius(10), Child = tb, Margin = new Thickness(0, 0, 6, 0) };
        b.SetResourceReference(Border.BackgroundProperty, background);
        return b;
    }

    public static DataGrid Grid(params (string Header, string Path, double Width)[] cols)
    {
        var g = new DataGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(1),
            RowHeight = 34,
            CanUserAddRows = false,
            SelectionMode = DataGridSelectionMode.Single
        };
        // P2-C1: สไตล์ตารางมาตรฐาน (ล้นแล้วเลื่อนแนวนอนได้) - ค่าที่ตั้งตรงด้านบนยังชนะสไตล์
        g.SetResourceReference(FrameworkElement.StyleProperty, "ScrollDataGrid");
        g.SetResourceReference(Control.BorderBrushProperty, "Brush.Border.Default");
        g.SetResourceReference(DataGrid.HorizontalGridLinesBrushProperty, "Brush.Border.Default");
        g.SetResourceReference(DataGrid.ColumnHeaderStyleProperty, "ConsoleGridColumnHeaderStyle");
        g.SetResourceReference(DataGrid.CellStyleProperty, "ConsoleGridCellStyle");
        g.SetResourceReference(DataGrid.RowStyleProperty, "ConsoleGridRowStyle");
        foreach (var (h, p, w) in cols)
        {
            // P2-F2: ข้อความยาวตัดท้ายด้วย … + tooltip แสดงเต็ม (เดิมล้นทับคอลัมน์ถัดไป เช่น ชื่อผู้ตอบในตารางตรวจอัตนัย)
            var trim = new Style(typeof(TextBlock));
            trim.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
            trim.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(4, 0, 8, 0)));
            trim.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new System.Windows.Data.Binding(p)));
            g.Columns.Add(new DataGridTextColumn
            {
                Header = h,
                Binding = new System.Windows.Data.Binding(p),
                ElementStyle = trim,
                Width = w <= 0 ? new DataGridLength(1, DataGridLengthUnitType.Star) : new DataGridLength(w)
            });
        }
        return g;
    }

    /// <summary>ข้อความผิดพลาด/สำเร็จแบบ toast (ดู ToastService) ตามผลของ API</summary>
    public static bool Report(bool ok, string message, string? successText = null)
    {
        if (!ok) ToastService.Error(message);
        else if (successText is not null) ToastService.Success(successText);
        return ok;
    }

    public static List<string> Lines(string text) =>
        text.Split(new[] { '\r', '\n', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    public static string Join(IEnumerable<string> lines) => string.Join(Environment.NewLine, lines);

    /// <summary>เวลานับถอยหลัง mm:ss / h:mm:ss</summary>
    public static string Countdown(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";
    }

    /// <summary>ConfirmWindow เดิมของแอป (DialogHost) - true = ยืนยัน</summary>
    /// <summary>P2-L1: <paramref name="danger"/> ส่งเองที่จุดเรียก (ลบ/จบรอบ = true) · true = ปุ่มแดง Enter ไม่ทำงาน</summary>
    public static bool Confirm(string message, string title, DependencyObject owner, string confirmText, bool danger = false) =>
        ConfirmWindow.Show(message, title, Window.GetWindow(owner), confirmText, danger);
}

/// <summary>
/// dialog ฝังใน DialogHost ของ MainWindow (แบบเดียวกับ UI-3b) · ผลลัพธ์ส่งผ่าน <see cref="Close"/> · Esc = ผลว่าง (default)
/// P2-C1: ใช้ <see cref="OnionProcOparetor.UI.Controls.DialogShell"/> (หัว + เนื้อหาเลื่อนได้ + แถบปุ่มชิดล่างขวา)
/// แทนการ์ด/DockPanel ที่เขียนเอง · ปุ่มหลักขวาสุด ปุ่มรองชิดกันทางซ้าย ปุ่มอันตรายแยกซ้ายสุด
/// </summary>
internal class ExamDialog<T> : UserControl
{
    public event Action<T?>? ResultChosen;

    protected OnionProcOparetor.UI.Controls.DialogShell Shell { get; }
    protected StackPanel Body { get; } = new();
    protected TextBlock Status { get; } = Ui.Caption("", 8, 0);
    /// <summary>ปุ่มหลักที่ <see cref="Finish"/> สร้าง (null ถ้าไม่มี)</summary>
    protected Button? PrimaryButton { get; private set; }

    protected ExamDialog(string title, double width, string? subtitle = null)
    {
        Shell = new OnionProcOparetor.UI.Controls.DialogShell
        {
            Title = title,
            Subtitle = subtitle ?? "",
            ShowFrame = true,
            Width = width,
            MaxWidth = Math.Max(560, width),
            Content = Body,
        };
        Content = Shell;
        Status.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Danger.Default");
    }

    /// <summary>ต่อท้ายสถานะ + ปุ่มล่าง (เรียกท้ายคอนสตรักเตอร์ของคลาสลูก)</summary>
    protected void Finish(string? primaryText, Action? primary, string cancelText = "ยกเลิก")
    {
        Body.Children.Add(Status);
        var cancel = Ui.Btn(cancelText, () => Close(default));
        OnionProcOparetor.UI.Controls.DialogShell.SetRole(cancel, OnionProcOparetor.UI.Controls.DialogButtonRole.Secondary);
        Shell.Buttons.Add(cancel);
        if (primaryText is not null && primary is not null)
        {
            var b = Ui.Btn(primaryText, primary, primary: true);
            OnionProcOparetor.UI.Controls.DialogShell.SetRole(b, OnionProcOparetor.UI.Controls.DialogButtonRole.Primary);
            OnionProcOparetor.UI.Controls.DialogHost.SetIsDefaultButton(b, true);
            Shell.Buttons.Add(b);
            PrimaryButton = b;
        }
    }

    /// <summary>ปุ่มอันตราย (ลบ) แยกซ้ายสุดของแถบปุ่ม</summary>
    protected void AddDanger(string text, Action click)
    {
        var b = Ui.Btn(text, click, danger: true);
        OnionProcOparetor.UI.Controls.DialogShell.SetRole(b, OnionProcOparetor.UI.Controls.DialogButtonRole.Danger);
        Shell.Buttons.Add(b);
    }

    protected void Close(T? result) => ResultChosen?.Invoke(result);

    public static Task<T?> ShowAsync(DependencyObject owner, ExamDialog<T> dialog)
    {
        var main = (MainWindow)Window.GetWindow(owner)!;
        dialog.ResultChosen += r => main.DialogHost.CloseTop(r);
        return main.DialogHost.ShowAsync<T>(dialog);
    }
}