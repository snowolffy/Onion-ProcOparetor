using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using OnionProcOparetor.ExamShell.Services;

namespace OnionProcOparetor.ExamShell.Views;

/// <summary>สีของหัวจอสอบ: พื้นตามที่ครูเลือก (null = เข้มเดิม) · ตัวอักษรขาว/ดำเลือกอัตโนมัติด้วย contrast ที่สูงกว่า</summary>
public sealed record HeaderPalette(Color Back, Color Text, Color SubText, Color ButtonBack, Color ButtonText, Color Warn, Color Crit, bool IsDark)
{
    public const string DefaultHex = "#22252A";

    public static bool TryParse(string? hex, out Color c)
    {
        c = default;
        if (string.IsNullOrWhiteSpace(hex) || hex.Length != 7 || hex[0] != '#') return false;
        try { c = (Color)ColorConverter.ConvertFromString(hex); return true; }
        catch { return false; }
    }

    private static double Lin(byte v) { var x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }

    /// <summary>ความสว่างเชิงสัมพัทธ์ (WCAG) 0..1</summary>
    public static double Luminance(Color c) => 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);

    public static HeaderPalette For(string? hex)
    {
        if (!TryParse(hex, out var back)) TryParse(DefaultHex, out back);
        var l = Luminance(back);
        // contrast กับขาว = 1.05/(L+0.05) · กับดำ = (L+0.05)/0.05 · เลือกอันที่สูงกว่า (จุดตัด L ≈ 0.179)
        var dark = 1.05 / (l + 0.05) >= (l + 0.05) / 0.05;
        return dark
            ? new HeaderPalette(back, Colors.White, Color.FromRgb(0xC9, 0xCC, 0xD1), Color.FromRgb(0xE3, 0xE5, 0xE8), Color.FromRgb(0x1F, 0x23, 0x28),
                Color.FromRgb(0xF5, 0xB3, 0x01), Color.FromRgb(0xFF, 0x5A, 0x4F), true)
            : new HeaderPalette(back, Color.FromRgb(0x1F, 0x23, 0x28), Color.FromRgb(0x4B, 0x51, 0x5B), Color.FromRgb(0x22, 0x25, 0x2A), Colors.White,
                Color.FromRgb(0xB4, 0x53, 0x09), Color.FromRgb(0xB4, 0x23, 0x18), false);
    }
}

/// <summary>หน้าทำโจทย์ (ดู QuestionView.xaml) · เก็บคำตอบลง QuestionState แล้วยิง AnswerChanged ให้ host ส่งขึ้น Server</summary>
public partial class QuestionView : UserControl
{
    private static readonly string[] ThaiLetters = { "ก", "ข", "ค", "ง", "จ", "ฉ", "ช", "ซ", "ฌ", "ญ" };
    private const int EssayLimit = 8000;
    private const int TwoColumnMaxChars = 34;   // ยาวกว่านี้ถือว่าเกิน 1 บรรทัดในครึ่งความกว้าง

    private List<QuestionState> _qs = new();
    private bool _noBacktrack;
    private int _index;
    private bool _inputEnabled = true;
    private readonly DispatcherTimer _textDebounce = new() { Interval = TimeSpan.FromMilliseconds(700) };
    private QuestionState? _dirtyText;
    private readonly Dictionary<string, ImageSource> _imageCache = new();
    private int _renderToken;
    private HeaderPalette _pal = HeaderPalette.For(null);
    private int _lastSecs = -1;
    private ImageSource? _questionImage;
    private TextBox? _textBox;
    // ตะขอสำหรับสคริปต์ทดสอบ (--script): จำลองการกดตัวเลือกที่ n ของข้อปัจจุบัน
    private readonly List<Action> _optionHooks = new();
    private readonly List<Action> _optionZoomHooks = new();
    /// <summary>ทดสอบ: กดปุ่มแว่นขยายของรูปตัวเลือกที่ n (เริ่ม 0)</summary>
    public bool ZoomOption(int n) { if (n < 0 || n >= _optionZoomHooks.Count) return false; _optionZoomHooks[n](); return true; }

    public QuestionView()
    {
        InitializeComponent();
        _textDebounce.Tick += (_, _) => CommitText();
        SizeChanged += (_, _) => ApplyHeaderSize();
        SetHeader("", null, null);
    }

    /// <summary>โหลดรูปจาก path ของ Server (host ตั้งให้) · null = โหลดไม่ได้</summary>
    public Func<string, Task<ImageSource?>>? ImageLoader { get; set; }

    public event Action<QuestionState>? AnswerChanged;
    /// <summary>ย้ายข้อสำเร็จแล้ว (index ใหม่) - host ส่ง POST position</summary>
    public event Action<int>? Navigated;
    public event Action? SubmitRequested;
    public event Action? RaiseHandRequested;
    /// <summary>ตัวเลขนับถอยหลังเปลี่ยน (ข้อความ hh:mm:ss) - ใช้ล็อกทดสอบความตรงกันของนาฬิกา</summary>
    public event Action<string>? CountdownChanged;

    public int CurrentIndex => _index;
    public int AnsweredCount => _qs.Count(q => q.Answered);
    public int Total => _qs.Count;
    public IReadOnlyList<QuestionState> Questions => _qs;
    public string CountdownText => TimeText.Text;
    public bool IsZoomOpen => ZoomOverlay.Visibility == Visibility.Visible;

    // ------------------------------------------------------------ หัวจอ

    /// <summary>text1 = ชื่อชุดสอบ · text2 = คำอธิบาย (ว่าง = ไม่แสดง) · colorHex = สีแถบ (null = ค่าเริ่มต้น)</summary>
    public void SetHeader(string text1, string? text2, string? colorHex)
    {
        Text1.Text = text1;
        Text2.Text = text2 ?? "";
        Text2.Visibility = string.IsNullOrWhiteSpace(text2) ? Visibility.Collapsed : Visibility.Visible;
        _pal = HeaderPalette.For(colorHex);
        HeaderBar.Background = new SolidColorBrush(_pal.Back);
        Text1.Foreground = new SolidColorBrush(_pal.Text);
        Text2.Foreground = new SolidColorBrush(_pal.SubText);
        SubmitButton.Background = new SolidColorBrush(_pal.ButtonBack);
        SubmitButton.Foreground = new SolidColorBrush(_pal.ButtonText);
        ApplyTimerColor();
    }

    private void ApplyHeaderSize()
    {
        // ออกแบบที่ 1920x1080 แล้วขยาย/ย่อทั้งหน้าด้วยตัวคูณเดียว (ไม่บิดสัดส่วน ไม่มีขอบเว้น)
        // ตัวคูณ = min(กว้าง/1920, สูง/1080) จำกัด 0.6–1.5 · LayoutTransform ทำให้เนื้อหาเต็มพื้นที่จริง
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        var s = Math.Clamp(Math.Min(ActualWidth / 1920.0, ActualHeight / 1080.0), 0.6, 1.5);
        Root.LayoutTransform = new ScaleTransform(s, s);
    }

    /// <summary>กล่องชื่อผู้สอบก้นแถบเลขข้อ: ชื่อ + (รหัส · เครื่อง)</summary>
    public void SetExaminee(string name, string? sub)
    {
        ExamineeName.Text = name;
        ExamineeSub.Text = sub ?? "";
        ExamineeInitial.Text = string.IsNullOrWhiteSpace(name) ? "?" : name.Trim().Substring(0, 1);
    }

    public void SetLogo(ImageSource? logo)
    {
        LogoImage.Source = logo;
        LogoHost.Visibility = logo is null ? Visibility.Collapsed : Visibility.Visible;   // ปิดโลโก้ = ข้อความชิดซ้าย ไม่เว้นที่
        TitleHost.Margin = new Thickness(logo is null ? 28 : 22, 0, 22, 0);
    }

    /// <summary>นาฬิกาใหญ่ ชม:นาที:วินาที · host คำนวณวินาทีที่เหลือ (ceil, ตามเวลา Server) · เหลือง &lt; 5 นาที แดง &lt; 1 นาที</summary>
    public void SetCountdown(int totalSeconds)
    {
        if (totalSeconds < 0) totalSeconds = 0;
        var text = $"{totalSeconds / 3600:00}:{totalSeconds % 3600 / 60:00}:{totalSeconds % 60:00}";
        _lastSecs = totalSeconds;
        if (TimeText.Text != text)
        {
            TimeText.Text = text;
            CountdownChanged?.Invoke(text);
        }
        ApplyTimerColor();
    }

    private void ApplyTimerColor()
    {
        var c = _lastSecs < 0 ? _pal.Text : _lastSecs < 60 ? _pal.Crit : _lastSecs < 300 ? _pal.Warn : _pal.Text;
        TimeText.Foreground = new SolidColorBrush(c);
    }

    public void SetSaveStatus(string text) => SaveText.Text = text;

    public void SetInputEnabled(bool enabled)
    {
        _inputEnabled = enabled;
        AnswerHost.IsEnabled = enabled;
        HandButton.IsEnabled = true;
        SubmitButton.IsEnabled = enabled;
        UpdateNavButtons();
        RefreshNavigator();
    }

    public void Load(IEnumerable<QuestionState> questions, bool noBacktrack, int startIndex)
    {
        _qs = questions.ToList();
        _noBacktrack = noBacktrack;
        _index = Math.Clamp(startIndex, 0, Math.Max(0, _qs.Count - 1));
        _imageCache.Clear();
        BuildLegend();
        BuildNavigator();
        Render();
    }

    // ------------------------------------------------------------ ตะขอสำหรับสคริปต์ทดสอบ (ไม่ได้ใช้ในโหมดปกติ)

    public bool AutoChoose(int optionIndex)
    {
        if (optionIndex < 0 || optionIndex >= _optionHooks.Count) return false;
        _optionHooks[optionIndex]();
        return true;
    }

    public bool AutoType(string text)
    {
        if (_textBox is null) return false;
        _textBox.Text = text;
        return true;
    }

    // ------------------------------------------------------------ แถบเลขข้อ

    private void BuildLegend()
    {
        NavLegend.Children.Clear();
        void Item(string bg, string border, string label)
        {
            var sw = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1.5), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            sw.SetResourceReference(Border.BackgroundProperty, bg);
            sw.SetResourceReference(Border.BorderBrushProperty, border);
            var t = new TextBlock { Text = label, FontSize = 17, VerticalAlignment = VerticalAlignment.Center };
            t.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text.Secondary");
            NavLegend.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 14, 6), Children = { sw, t } });
        }
        Item("Brush.Accent.Default", "Brush.Accent.Default", "ข้อนี้");
        Item("Brush.Badge.Online.Background", "Brush.Status.Online", "ตอบแล้ว");
        Item("Brush.Background.Card", "Brush.Border.Strong", "ยังไม่ตอบ");
        if (_noBacktrack) Item("Brush.Background.Sunken", "Brush.Border.Default", "ย้อนไม่ได้");
    }

    private void BuildNavigator()
    {
        NavGrid.Children.Clear();
        for (var i = 0; i < _qs.Count; i++)
        {
            var idx = i;
            var b = new Button { Content = (i + 1).ToString(), Style = (Style)FindResource("NavCell"), Width = 48, Height = 48, FontSize = 16, Margin = new Thickness(0, 0, 8, 8) };
            System.Windows.Automation.AutomationProperties.SetName(b, $"ข้อ {i + 1}");
            b.Click += (_, _) => TryMove(idx);
            NavGrid.Children.Add(b);
        }
        RefreshNavigator();
    }

    private void RefreshNavigator()
    {
        NavTitle.Text = $"ข้อ (ตอบแล้ว {AnsweredCount}/{_qs.Count})";
        for (var i = 0; i < NavGrid.Children.Count && i < _qs.Count; i++)
        {
            var b = (Button)NavGrid.Children[i];
            b.Tag = i == _index ? "on"
                : _noBacktrack && i < _index ? "lock"
                : _qs[i].Answered ? "done" : "";
            // ห้ามย้อน: เลขข้อกดไม่ได้เลย (ไปได้แค่ "ข้อถัดไป") · ปกติ: กดไปข้อไหนก็ได้
            b.IsHitTestVisible = _inputEnabled && !_noBacktrack;
        }
    }

    // ------------------------------------------------------------ เลื่อนข้อ

    private bool CanGoPrev => _inputEnabled && !_noBacktrack && _index > 0;
    private bool CanGoNext => _inputEnabled && _index < _qs.Count - 1;

    private void UpdateNavButtons()
    {
        // ข้อก่อนหน้า: แสดงเสมอ แต่จางเมื่อกดไม่ได้ (ชุดห้ามย้อน/ข้อแรก) · ข้อถัดไป: ซ่อนที่ข้อสุดท้าย (ส่งด้วยปุ่มบนหัวจอ)
        PrevButton.IsEnabled = CanGoPrev;
        PrevButton.Opacity = CanGoPrev ? 1 : 0.45;
        NextButton.IsEnabled = CanGoNext;
        NextButton.Visibility = _index < _qs.Count - 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    public void TryMove(int to)
    {
        if (!_inputEnabled || to < 0 || to >= _qs.Count || to == _index) return;
        if (_noBacktrack && to < _index) return;
        CommitText();
        _index = to;
        Render();
        Navigated?.Invoke(to);
    }

    private void PrevButton_Click(object sender, RoutedEventArgs e) => TryMove(_index - 1);
    private void NextButton_Click(object sender, RoutedEventArgs e) => TryMove(_index + 1);
    private void SubmitButton_Click(object sender, RoutedEventArgs e) { CommitText(); SubmitRequested?.Invoke(); }
    private void HandButton_Click(object sender, RoutedEventArgs e) => RaiseHandRequested?.Invoke();

    /// <summary>ส่งคำตอบข้อความที่ค้าง debounce ไปทันที (ก่อนย้ายข้อ/ส่งข้อสอบ)</summary>
    public void CommitText()
    {
        _textDebounce.Stop();
        if (_dirtyText is null) return;
        var q = _dirtyText;
        _dirtyText = null;
        AnswerChanged?.Invoke(q);
        RefreshNavigator();
    }

    // ------------------------------------------------------------ ขยายรูป (q12)

    private void OpenZoom(ImageSource? src, string? title = null)
    {
        if (src is null) return;
        ZoomTitle.Text = title ?? "";
        ZoomTitle.Visibility = string.IsNullOrEmpty(title) ? Visibility.Collapsed : Visibility.Visible;
        ZoomImage.Source = src;
        ZoomOverlay.Visibility = Visibility.Visible;
        ZoomOverlay.Focus();
    }

    public void CloseZoom()
    {
        ZoomOverlay.Visibility = Visibility.Collapsed;
        ZoomImage.Source = null;
    }

    /// <summary>ทดสอบ: เปิดรูปโจทย์เต็มจอ (เหมือนกดรูป)</summary>
    public void OpenQuestionImageZoom() => OpenZoom(_questionImage);

    private void QuestionImage_Click(object sender, MouseButtonEventArgs e) => OpenZoom(_questionImage);
    private void Zoom_Click(object sender, MouseButtonEventArgs e) => CloseZoom();

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && IsZoomOpen) { CloseZoom(); e.Handled = true; }
    }

    // ------------------------------------------------------------ วาดโจทย์

    private void Render()
    {
        if (_qs.Count == 0) return;
        var token = ++_renderToken;
        var q = _qs[_index];
        var d = q.Dto;

        var typeName = d.Type switch
        {
            "Choice" => d.MultiSelect ? "ปรนัย (เลือกได้หลายข้อ)" : "ปรนัย",
            "TrueFalse" => "ถูก/ผิด",
            "ShortAnswer" => "เติมคำ",
            "Essay" => "อัตนัย",
            _ => d.Type
        };
        MetaText.Text = $"ข้อ {_index + 1} จาก {_qs.Count} · {typeName} · {d.Points.ToString("0.##")} คะแนน" + (d.Type == "Essay" ? " (ครูตรวจ)" : "");
        QuestionText.Text = d.Text;
        MultiHint.Visibility = d.Type == "Choice" && d.MultiSelect ? Visibility.Visible : Visibility.Collapsed;
        QuestionScroll.ScrollToTop();

        // รูปโจทย์: ไม่มีรูป = โจทย์เต็มกว้าง (คอลัมน์รูปยุบเป็น 0)
        _questionImage = null;
        ImageBox.Visibility = Visibility.Collapsed;
        TextColumn.Width = new GridLength(1, GridUnitType.Star);
        ImageColumn.Width = new GridLength(0);
        QuestionImage.Source = null;
        LoadQuestionImage(d.ImageUrl, token);

        AnswerHost.Children.Clear();
        _optionHooks.Clear();
        _optionZoomHooks.Clear();
        _textBox = null;
        switch (d.Type)
        {
            case "Choice": BuildChoice(q, token); break;
            case "TrueFalse": BuildTrueFalse(q); break;
            case "ShortAnswer": BuildText(q, multiline: false); break;
            default: BuildText(q, multiline: true); break;
        }

        UpdateNavButtons();
        RefreshNavigator();
    }

    private async void LoadQuestionImage(string? url, int token)
    {
        var src = await GetImageAsync(url);
        if (src is null || token != _renderToken) return;
        _questionImage = src;
        QuestionImage.Source = src;
        ImageBox.Visibility = Visibility.Visible;
        // รูปกินราว 38% ของครึ่งบน (ไม่เกิน ~400px บนจอ 1440)
        TextColumn.Width = new GridLength(1.65, GridUnitType.Star);
        ImageColumn.Width = new GridLength(1, GridUnitType.Star);
    }

    private void BuildChoice(QuestionState q, int token)
    {
        var multi = q.Dto.MultiSelect;
        var opts = q.Dto.Options;
        var buttons = new List<(ToggleButton Btn, int Id)>();
        var hasImages = opts.Any(o => !string.IsNullOrEmpty(o.ImageUrl));
        // ตัวเลือกมีรูป = การ์ด 4 คอลัมน์ · ข้อความสั้นทั้งหมด = 2 คอลัมน์ · ยาวเกิน ~34 ตัวอักษร/มีขึ้นบรรทัด = 1 คอลัมน์
        var twoCol = !hasImages && opts.Count > 1 && opts.All(o => o.Text.Length <= TwoColumnMaxChars && !o.Text.Contains('\n'));

        Panel host = hasImages ? new UniformGrid { Columns = Math.Clamp(opts.Count, 1, 4), VerticalAlignment = VerticalAlignment.Top }
            : twoCol ? new UniformGrid { Columns = 2, VerticalAlignment = VerticalAlignment.Top }
            : new StackPanel();
        AnswerHost.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = host, Padding = new Thickness(0, 0, 8, 0) });

        for (var i = 0; i < opts.Count; i++)
        {
            var o = opts[i];
            var label = $"{(i < ThaiLetters.Length ? ThaiLetters[i] : (i + 1).ToString())}. {o.Text}".TrimEnd(' ', '.');
            if (o.Text.Length == 0 && !hasImages) label += ".";
            var text = new OnionProcOparetor.MathText.MathTextBlock { Text = label, TextWrapping = TextWrapping.Wrap, FontSize = 24, VerticalAlignment = VerticalAlignment.Center };

            var btn = new ToggleButton
            {
                Style = (Style)FindResource(hasImages ? "ExamOptionCard" : "ExamOption"),
                Tag = multi ? "multi" : null,
                IsChecked = q.Selected.Contains(o.Id),
                MinHeight = 76,
                FontSize = 24,
                Margin = hasImages || twoCol ? new Thickness(0, 0, 12, 12) : new Thickness(0, 0, 0, 12)
            };
            if (hasImages)
            {
                var content = new Grid();
                content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                text.Margin = new Thickness(30, 0, 0, 8);
                content.Children.Add(text);
                var box = new Border { Height = 220, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1.5), Visibility = o.ImageUrl is null ? Visibility.Collapsed : Visibility.Visible };
                box.SetResourceReference(Border.BorderBrushProperty, "Brush.Border.Default");
                box.SetResourceReference(Border.BackgroundProperty, "Brush.Background.Sunken");
                var img = new Image { Stretch = Stretch.Uniform, Margin = new Thickness(4) };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                var zoom = new Button { Content = "⤢", Width = 38, Height = 38, FontSize = 20, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 4, 0), Padding = new Thickness(0), Visibility = Visibility.Collapsed, ToolTip = "ขยายรูป" };
                zoom.SetResourceReference(Button.StyleProperty, "ButtonSecondary");
                var letter = i < ThaiLetters.Length ? ThaiLetters[i] : (i + 1).ToString();
                // ปุ่มแว่นขยาย: เปิดรูปเต็มจอ โดยไม่ toggle ตัวเลือก (Handled กันคลิกทะลุไปที่การ์ด)
                zoom.Click += (_, e) => { e.Handled = true; OpenZoom(img.Source, $"ตัวเลือก {letter}."); };
                _optionZoomHooks.Add(() => OpenZoom(img.Source, $"ตัวเลือก {letter}."));
                box.Child = new Grid { Children = { img, zoom } };
                Grid.SetRow(box, 1);
                content.Children.Add(box);
                btn.Content = content;
                _ = LoadOptionImageAsync(img, zoom, o.ImageUrl, token);
            }
            else btn.Content = text;

            var optionId = o.Id;
            void Handle()
            {
                if (multi)
                {
                    if (btn.IsChecked == true) { if (!q.Selected.Contains(optionId)) q.Selected.Add(optionId); }
                    else q.Selected.Remove(optionId);
                }
                else
                {
                    // ตัวเดียว: เลือกใหม่แทนอันเดิม · กดซ้ำอันเดิม = คงไว้ (ไม่ปล่อยให้ toggle ออกเอง)
                    btn.IsChecked = true;
                    q.Selected.Clear();
                    q.Selected.Add(optionId);
                    foreach (var (b, _) in buttons) if (b != btn) b.IsChecked = false;
                }
                AnswerChanged?.Invoke(q);
                RefreshNavigator();
            }
            btn.Click += (_, _) => Handle();
            _optionHooks.Add(() => { btn.IsChecked = !btn.IsChecked; Handle(); });
            buttons.Add((btn, o.Id));
            host.Children.Add(btn);
        }
    }

    private async Task LoadOptionImageAsync(Image target, Button zoom, string? url, int token)
    {
        var src = await GetImageAsync(url);
        if (src is null || token != _renderToken) return;
        target.Source = src;
        zoom.Visibility = Visibility.Visible;
    }

    private void BuildTrueFalse(QuestionState q)
    {
        // ถูก/ผิด = 2 ปุ่มใหญ่เต็มความกว้าง
        ToggleButton Big(string text, bool value) => new()
        {
            Content = new TextBlock { Text = text, FontSize = 32, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center },
            Style = (Style)FindResource("ExamOption"),
            IsChecked = q.BoolValue == value,
            MinHeight = 120,
            Margin = new Thickness(0, 0, 12, 12)
        };
        var yes = Big("ถูก", true);
        var no = Big("ผิด", false);
        void Pick(bool value)
        {
            q.BoolValue = value;
            yes.IsChecked = value;
            no.IsChecked = !value;
            AnswerChanged?.Invoke(q);
            RefreshNavigator();
        }
        yes.Click += (_, _) => Pick(true);
        no.Click += (_, _) => Pick(false);
        _optionHooks.Add(() => Pick(true));
        _optionHooks.Add(() => Pick(false));
        AnswerHost.Children.Add(new UniformGrid { Columns = 2, VerticalAlignment = VerticalAlignment.Top, Children = { yes, no } });
    }

    private void BuildText(QuestionState q, bool multiline)
    {
        // เติมคำ/อัตนัย = ช่องกรอกเต็มความสูงครึ่งล่าง · เติมคำ Enter ไม่ขึ้นบรรทัดใหม่ · อัตนัยนับตัวอักษร
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var label = new TextBlock { Text = "คำตอบ", FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) };
        label.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text.Secondary");
        grid.Children.Add(label);

        var box = new TextBox
        {
            Text = q.Text ?? "",
            FontSize = 22,
            Padding = new Thickness(16, 14, 16, 14),
            MaxLength = EssayLimit,
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = multiline,
            VerticalContentAlignment = VerticalAlignment.Top,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Grid.SetRow(box, 1);
        grid.Children.Add(box);

        var hintRow = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        var hint = new TextBlock { FontSize = 14, Text = multiline ? "ขึ้นบรรทัดใหม่ได้ · บันทึกอัตโนมัติ" : "พิมพ์คำตอบสั้นๆ · บันทึกอัตโนมัติ" };
        var count = new TextBlock { FontSize = 14, HorizontalAlignment = HorizontalAlignment.Right };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text.Secondary");
        count.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text.Secondary");
        if (multiline) { DockPanel.SetDock(count, Dock.Right); hintRow.Children.Add(count); }
        hintRow.Children.Add(hint);
        Grid.SetRow(hintRow, 2);
        grid.Children.Add(hintRow);

        void UpdateCount() => count.Text = $"{box.Text.Length:N0} / {EssayLimit:N0} ตัวอักษร";
        UpdateCount();
        box.TextChanged += (_, _) =>
        {
            q.Text = box.Text;
            _dirtyText = q;
            _textDebounce.Stop();
            _textDebounce.Start();
            UpdateCount();
            RefreshNavigator();
        };
        _textBox = box;
        AnswerHost.Children.Add(grid);
        box.Focus();
        box.CaretIndex = box.Text.Length;
    }

    // ------------------------------------------------------------ รูป

    private async Task<ImageSource?> GetImageAsync(string? url)
    {
        if (string.IsNullOrEmpty(url) || ImageLoader is null) return null;
        try
        {
            if (_imageCache.TryGetValue(url, out var src)) return src;
            var loaded = await ImageLoader(url);
            if (loaded is null) return null;
            _imageCache[url] = loaded;
            return loaded;
        }
        catch { return null; }
    }
}
