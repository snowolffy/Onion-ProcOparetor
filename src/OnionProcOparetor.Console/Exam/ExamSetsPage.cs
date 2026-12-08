using System.Windows;
using System.Windows.Controls;
using OnionProcOparetor.Console.Models;
using OnionProcOparetor.Console.Services;

namespace OnionProcOparetor.Console.Exam;

/// <summary>
/// ชุดสอบ (M1-4) ตาม wireframe m1-sets: รายการชุดทางซ้าย + ฟอร์มแก้ทางขวา (โจทย์ / ตัวตนผู้สอบ / กันลอก / คะแนน /
/// โปรแกรม+เว็บที่อนุญาต / ตอนหมดเวลา) + แชร์ + เปิดรอบสอบ
/// ต่างจาก wireframe: โปรแกรม/เว็บที่อนุญาตเป็นช่องกรอกในหน้าเลย (ไม่ใช่ปุ่ม "เลือก…" เปิด dialog) ·
/// "เลือกคลัง" = แถวแหล่งโจทย์หลายแถว (คลัง + หมวด + ใช้ทุกข้อ/สุ่ม N/เลือกเอง) · ยังไม่มีปุ่ม "ทดลองทำ"
/// </summary>
public sealed class ExamSetsPage : UserControl
{
    private ApiClient? _api;
    private Func<List<ClientMachineDto>> _getClients = () => new();
    private readonly StackPanel _list = new();
    private readonly ContentControl _editorHost = new();
    private readonly ScrollViewer _editorScroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBlock _hint = Ui.Caption("เลือกชุดสอบทางซ้าย หรือกด \"+ ชุดสอบใหม่\"", 24);
    private List<ExamSetSummaryDto> _sets = new();
    private List<ExamBankDto> _banks = new();
    private readonly Dictionary<int, List<ExamQuestionDto>> _bankQuestions = new();

    // ---- ฟอร์ม ----
    private ExamSetDto _cur = new();
    private ExamSetSummaryDto? _curSummary;
    private readonly TextBox _title = Ui.Input();
    private readonly TextBox _desc = Ui.Input(multiline: true, height: 50);
    private readonly TextBox _minutes = Ui.Input("60", width: 80);
    private readonly RadioButton _idLogin = Ui.Radio("บังคับล็อกอิน (บัญชีนักเรียน · ต้องเปิดโมดูล Sign-in)", "id", true);
    private readonly RadioButton _idGuestInfo = Ui.Radio("Guest กรอกชื่อ + โรงเรียน + เลขที่นั่ง", "id");
    private readonly RadioButton _idAnon = Ui.Radio("Guest ไม่ระบุตัว", "id");
    private readonly CheckBox _shuffleQ = Ui.Check("สลับลำดับข้อ");
    private readonly CheckBox _shuffleO = Ui.Check("สลับตัวเลือก");
    private readonly CheckBox _noBack = Ui.Check("ทำทีละข้อ ห้ามย้อน");
    private readonly ComboBox _visibility = Ui.Combo(new object[] { "นักเรียนเห็นทันทีหลังส่ง (ส่วนที่ตรวจอัตโนมัติ)", "ไม่เห็น", "เห็นหลังครูประกาศ" });
    private readonly CheckBox _collect = Ui.Check("เก็บไฟล์งานอัตโนมัติ");
    private readonly CheckBox _proctorResults = Ui.Check("ผู้คุมสอบดูผลได้");
    // P2-E3: โลโก้ชุดสอบ (p2-exam-logo) - สวิตช์ + ตัวอย่าง + เลือกไฟล์/เอาออก (อัปโหลดทันที ไม่ต้องกดบันทึก ต้องเป็นชุดที่บันทึกแล้ว)
    private readonly CheckBox _showLogo = Ui.Check("แสดงโลโก้", true, 0);
    private readonly Image _logoPreview = new() { Stretch = System.Windows.Media.Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
    private readonly TextBlock _logoPlaceholder = Ui.Caption("ยังไม่มีโลโก้");
    private Button _logoPick = null!;
    private Button _logoRemove = null!;
    private readonly TextBlock _logoNote = Ui.Caption("PNG / JPG ไม่เกิน 512 KB · แสดงมุมซ้ายของหัวจอสอบ · เก็บใน exam.db ส่งไปกับชุดสอบ (เครื่องนักเรียนไม่ต้องเก็บไฟล์)", 8, 0);
    // P2-E7: สีแถบหัวจอสอบ (null = ค่าเริ่มต้น #22252A) - ปุ่มสีสำเร็จรูป + ช่อง hex + ปุ่ม "ค่าเริ่มต้น" + ตัวอย่างหัวจอย่อ
    private const string DefaultHeaderHex = "#22252A";
    private static readonly string[] HeaderPresets = { "#1E3A8A", "#0F766E", "#166534", "#9F1239", "#6D28D9", "#C2410C", "#E5E7EB", "#FDE68A" };
    private string? _headerColor;
    private bool _headerSync;
    private readonly TextBox _headerHex = Ui.Input(width: 110, placeholder: "#RRGGBB");
    private readonly Border _headerPreview = new() { Height = 54, CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 6, 14, 6) };
    private readonly TextBlock _headerPreviewT1 = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _headerPreviewT2 = new() { FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _headerPreviewTime = new() { FontSize = 20, FontWeight = FontWeights.SemiBold, Text = "00:42:17", VerticalAlignment = VerticalAlignment.Center };
    private readonly WrapPanel _headerSwatches = new();
    private readonly TextBox _folder = Ui.Input(width: 240);
    private readonly TextBox _pattern = Ui.Input(width: 120);
    private readonly StackPanel _sourceRows = new();
    private readonly List<SourceRow> _sources = new();
    private Button _shareButton = null!;
    private Button _openRoundButton = null!;
    private Button _deleteButton = null!;

    private static readonly string[] Modes = { "ใช้ทุกข้อ", "สุ่ม N ข้อ", "เลือกเอง" };

    private sealed class SourceRow
    {
        public ComboBox Bank = null!;
        public ComboBox Category = null!;
        public ComboBox Mode = null!;
        public TextBox Count = null!;
        public TextBlock Info = null!;
        public Button Pick = null!;
        public List<int> Fixed = new();
        public FrameworkElement Root = null!;
        public bool Loading;
    }

    public ExamSetsPage()
    {
        var newBtn = Ui.Btn("+ ชุดสอบใหม่", () => NewSet(), primary: true);
        newBtn.Margin = new Thickness(0, 0, 0, 10);
        var left = new DockPanel { Margin = new Thickness(0, 0, 14, 0) };
        DockPanel.SetDock(newBtn, Dock.Top);
        left.Children.Add(newBtn);
        // P2-E6: รายการโปรแกรมต้องห้ามทั้งระบบ (Admin เท่านั้น - แสดงเมื่อ Initialize รู้ Role)
        _forbiddenBtn = Ui.Btn("โปรแกรมต้องห้าม…", async () => await EditForbiddenAsync());
        _forbiddenBtn.Margin = new Thickness(0, 10, 0, 0);
        _forbiddenBtn.Visibility = Visibility.Collapsed;
        DockPanel.SetDock(_forbiddenBtn, Dock.Bottom);
        left.Children.Add(_forbiddenBtn);
        left.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _list });

        _editorHost.Content = _hint;
        BuildEditor();

        var root = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(280) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var h = Ui.Heading("ชุดสอบ");
        h.Margin = new Thickness(0, 0, 0, 10);
        Grid.SetColumnSpan(h, 2);
        root.Children.Add(h);
        Grid.SetRow(left, 1);
        root.Children.Add(left);
        Grid.SetRow(_editorHost, 1);
        Grid.SetColumn(_editorHost, 1);
        root.Children.Add(_editorHost);
        Content = root;

        IsVisibleChanged += async (_, e) => { if (e.NewValue is true) await ReloadAsync(); };
    }

    public void Initialize(ApiClient api, Func<List<ClientMachineDto>> getClients)
    {
        _api = api;
        _getClients = getClients;
        _forbiddenBtn.Visibility = api.IsAdmin ? Visibility.Visible : Visibility.Collapsed;
    }

    private Button _forbiddenBtn = null!;

    private async Task EditForbiddenAsync()
    {
        if (_api is null) return;
        var cur = await _api.GetExamForbiddenListAsync();
        if (cur is null) { ToastService.Error("โหลดรายการโปรแกรมต้องห้ามไม่สำเร็จ"); return; }
        var saved = await ExamDialog<List<string>>.ShowAsync(this, new ForbiddenProcessesDialog(_api, cur.Names, cur.Defaults));
        if (saved is not null) ToastService.Success("บันทึกรายการโปรแกรมต้องห้ามแล้ว");
    }

    /// <summary>เรียกจากหน้าอื่น (เช่นคุมสอบ) ให้ไปเปิดชุดนี้</summary>
    public async Task ReloadAsync(int? selectId = null)
    {
        if (_api is null) return;
        var keep = selectId ?? _cur.Id;
        _sets = await _api.GetExamSetsAsync() ?? new();
        _banks = await _api.GetExamBanksAsync() ?? new();

        _list.Children.Clear();
        foreach (var s in _sets)
        {
            var set = s;
            var item = new Border { Tag = set, Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 8), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(set.Id == keep && keep != 0 ? 2 : 1), Cursor = System.Windows.Input.Cursors.Hand };
            item.SetResourceReference(Border.BackgroundProperty, "Brush.Background.Card");
            item.SetResourceReference(Border.BorderBrushProperty, set.Id == keep && keep != 0 ? "Brush.Border.Strong" : "Brush.Border.Default");
            item.Child = new StackPanel { Children = { Ui.Text(set.Title, "Body", bold: true), Ui.Caption(set.Summary) } };
            item.MouseLeftButtonUp += async (_, _) => await OpenSetAsync(set.Id);
            _list.Children.Add(item);
        }
        if (_sets.Count == 0 && _cur.Id == 0 && _editorHost.Content == _hint) _hint.Text = "ยังไม่มีชุดสอบ · กด \"+ ชุดสอบใหม่\" เพื่อสร้างชุดแรก";

        // ทดสอบ/จับภาพ (--ui-preview --live): ONION_PREVIEW_OPEN_SET=<id> เปิดชุดนั้นเอง + เลื่อนไปส่วนสีแถบหัว
        if (_cur.Id == 0 && int.TryParse(Environment.GetEnvironmentVariable("ONION_PREVIEW_OPEN_SET"), out var previewId) && _sets.Any(s => s.Id == previewId))
        {
            await OpenSetAsync(previewId);
            _editorScroll.UpdateLayout();
            _headerPreview.BringIntoView();
            // ONION_PREVIEW_SHOT=<png>: จับภาพหน้านี้ด้วย RenderTargetBitmap ในแอป (หลังโหลดเสร็จ) แล้วปิดโปรแกรม
            if (Environment.GetEnvironmentVariable("ONION_PREVIEW_SHOT") is { Length: > 0 } shot)
            {
                await Task.Delay(800);
                UpdateLayout();
                var w = (int)ActualWidth; var h = (int)ActualHeight;
                var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                rtb.Render(this);
                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                using (var fs = System.IO.File.Create(shot)) enc.Save(fs);
                Application.Current.Shutdown();
            }
        }
    }

    // ==================== ฟอร์ม ====================

    private void BuildEditor()
    {
        _shareButton = Ui.Btn("แชร์…", async () => await ShareAsync());
        _openRoundButton = Ui.Btn("เปิดรอบสอบ…", async () => await OpenRoundAsync());
        _deleteButton = Ui.Btn("ลบชุด", async () => await DeleteAsync(), danger: true);
        // ชื่อชุดอยู่แถวบน · ปุ่มอยู่แถวล่างแบบ WrapPanel (หน้าต่างแคบก็ไม่ถูกตัด) · ลบชุด (danger) ชิดซ้ายสุด
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        var btns = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (var b in new[] { _deleteButton, _shareButton, _openRoundButton }) { b.Margin = new Thickness(0, 0, 8, 4); btns.Children.Add(b); }
        var saveBtn = Ui.Btn("บันทึก", async () => await SaveAsync(), primary: true);
        saveBtn.Margin = new Thickness(0, 0, 8, 4);
        btns.Children.Add(saveBtn);
        header.Children.Add(_title);
        header.Children.Add(btns);
        _title.FontSize = 16;

        var stack = new StackPanel { Margin = new Thickness(0, 0, 8, 12) };
        stack.Children.Add(header);
        stack.Children.Add(Ui.Section("คำอธิบาย (ไม่บังคับ)", _desc));
        stack.Children.Add(Ui.Section("โจทย์",
            _sourceRows,
            Ui.Row(Ui.Btn("+ เพิ่มแหล่งโจทย์ (จากคลัง)", () => AddSource(null))),
            Ui.Row(Ui.Text("เวลาสอบ", null), _minutes.Margin(8, 0, 8), Ui.Text("นาที", null))));
        stack.Children.Add(BuildLogoSection());
        stack.Children.Add(BuildHeaderColorSection());
        stack.Children.Add(Ui.Section("ตัวตนผู้สอบ", _idLogin, _idGuestInfo, _idAnon));
        stack.Children.Add(Ui.Section("กันลอก", _shuffleQ, _shuffleO, _noBack));
        stack.Children.Add(Ui.Section("คะแนน", _visibility, _proctorResults,
            Ui.Caption("ผู้คุมสอบเห็นสรุปและคะแนนรายคนของรอบที่ใช้ชุดนี้ (ไม่เห็นคำตอบ/ตรวจ/ส่งออก/ประกาศคะแนน)", 0, 2)));
        // P2-E1: ระหว่างสอบนักเรียนไม่ใช้โปรแกรมอื่น/เว็บเลย (ไม่มีช่อง "โปรแกรม/เว็บที่อนุญาต" แล้ว)
        stack.Children.Add(Ui.Section("ระหว่างสอบ",
            Ui.Caption("ล็อกคีย์ลัดที่ใช้ออกจากหน้าสอบ (Alt+Tab, ปุ่ม Windows, Alt+F4, Ctrl+Esc ฯลฯ) · ปิดเบราว์เซอร์ แอปแชต และโปรแกรม remote อัตโนมัติ · เว็บถูกบล็อกทั้งหมด · NetSupport ไม่ถูกปิด", 0, 2)));
        var timeUp = Ui.Check("ล็อกจอ \"หมดเวลา\" จนครูจบรอบ", true);
        timeUp.IsEnabled = false;
        // ผู้ใช้ตัดสิน 11 พ.ย.: พักการเก็บไฟล์อัตโนมัติตอนหมดเวลา (flow เดิมให้นักเรียนเลือกไฟล์เองใน Tray ซึ่งอาจถูก
        // Exam Shell บัง) · สอบปฏิบัติให้ครูขอไฟล์จากหน้าแจก/เก็บไฟล์หลังจบรอบ · _collect/_folder/_pattern เก็บไว้ใช้ตอนทำต่อ
        stack.Children.Add(Ui.Section("ตอนหมดเวลา", timeUp,
            Ui.Caption("สอบปฏิบัติ: ขอไฟล์งานจากหน้า \"แจก / เก็บไฟล์\" หลังจบรอบสอบ", 0, 4)));
        _editorScroll.Content = stack;
    }

    private UIElement BuildLogoSection()
    {
        _logoPick = Ui.Btn("เลือกไฟล์ภาพ…", async () => await PickLogoAsync());
        _logoRemove = Ui.Btn("เอาโลโก้ออก", async () => await RemoveLogoAsync());
        _logoPick.Margin = new Thickness(0, 0, 0, 6);
        var box = new Border
        {
            Width = 160, Height = 64, BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 14, 0),
            Child = new Grid { Children = { _logoPlaceholder, _logoPreview } }
        };
        box.SetResourceReference(Border.BorderBrushProperty, "Brush.Border.Strong");
        box.SetResourceReference(Border.BackgroundProperty, "Brush.Background.Sunken");
        _logoPlaceholder.HorizontalAlignment = HorizontalAlignment.Center;
        _logoPlaceholder.VerticalAlignment = VerticalAlignment.Center;
        _logoPreview.Margin = new Thickness(4);
        var btns = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        btns.Children.Add(_logoPick);
        btns.Children.Add(_logoRemove);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(box);
        row.Children.Add(btns);

        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(_showLogo, Dock.Right);
        head.Children.Add(_showLogo);
        head.Children.Add(Ui.Text("โลโก้บนจอสอบ", "Body", 0, 0, bold: true));
        return Ui.Section("", head, row, _logoNote,
            Ui.Caption("ปิดสวิตช์ = ไม่แสดง แต่ยังเก็บภาพไว้", 4, 0));
    }

    // ---- P2-E7: สีแถบหัวจอสอบ ----

    private static bool TryParseHex(string? s, out System.Windows.Media.Color c)
    {
        c = default;
        if (s is null || !System.Text.RegularExpressions.Regex.IsMatch(s.Trim(), "^#[0-9a-fA-F]{6}$")) return false;
        c = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(s.Trim());
        return true;
    }

    /// <summary>ตัวอักษรบนแถบ: ขาว/ดำตามความสว่างของสีพื้น (เหมือนที่ Exam Shell ใช้)</summary>
    private static System.Windows.Media.Color TextOn(System.Windows.Media.Color bg)
    {
        double Lin(byte v) { var x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
        var l = 0.2126 * Lin(bg.R) + 0.7152 * Lin(bg.G) + 0.0722 * Lin(bg.B);
        return 1.05 / (l + 0.05) < (l + 0.05) / 0.05 ?System.Windows.Media.Color.FromRgb(0x1F, 0x23, 0x28) : System.Windows.Media.Colors.White;
    }

    private UIElement BuildHeaderColorSection()
    {
        foreach (var hex in HeaderPresets)
        {
            var h = hex;
            var sw = new Button
            {
                Width = 30, Height = 30, Margin = new Thickness(0, 0, 8, 6), ToolTip = h, Cursor = System.Windows.Input.Cursors.Hand,
                Background = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(h)),
                BorderThickness = new Thickness(1.5)
            };
            sw.SetResourceReference(Button.BorderBrushProperty, "Brush.Border.Strong");
            sw.Click += (_, _) => SetHeaderColor(h);
            _headerSwatches.Children.Add(sw);
        }
        _headerHex.TextChanged += (_, _) =>
        {
            if (_headerSync) return;
            if (TryParseHex(_headerHex.Text, out _)) { _headerColor = _headerHex.Text.Trim().ToUpperInvariant(); UpdateHeaderPreview(); }
        };
        _title.TextChanged += (_, _) => UpdateHeaderPreview();
        _desc.TextChanged += (_, _) => UpdateHeaderPreview();
        var reset = Ui.Btn("ค่าเริ่มต้น", () => SetHeaderColor(null));
        reset.Margin = new Thickness(8, 0, 0, 0);

        var time = new Border { Child = _headerPreviewTime, VerticalAlignment = VerticalAlignment.Center };
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _headerPreviewT1, _headerPreviewT2 } };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(titles);
        Grid.SetColumn(time, 1);
        grid.Children.Add(time);
        _headerPreview.Child = grid;
        _headerPreview.Margin = new Thickness(0, 4, 0, 0);

        UpdateHeaderPreview();
        return Ui.Section("สีแถบหัวจอสอบ", _headerSwatches,
            Ui.Row(Ui.Text("รหัสสี", null), _headerHex.Margin(8, 0, 0), reset),
            Ui.Caption("ตัวอักษรบนแถบเป็นสีขาว/ดำอัตโนมัติตามความสว่างของสีที่เลือก · ค่าเริ่มต้น = สีเข้มเดิม", 0, 2),
            _headerPreview);
    }

    private void SetHeaderColor(string? hex)
    {
        _headerColor = hex;
        _headerSync = true;
        _headerHex.Text = hex ?? "";
        _headerSync = false;
        UpdateHeaderPreview();
    }

    private void UpdateHeaderPreview()
    {
        TryParseHex(_headerColor ?? DefaultHeaderHex, out var bg);
        var fg = TextOn(bg);
        _headerPreview.Background = new System.Windows.Media.SolidColorBrush(bg);
        var brush = new System.Windows.Media.SolidColorBrush(fg);
        var dim = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0xCC, fg.R, fg.G, fg.B));
        _headerPreviewT1.Foreground = brush;
        _headerPreviewT2.Foreground = dim;
        _headerPreviewTime.Foreground = brush;
        _headerPreviewT1.Text = string.IsNullOrWhiteSpace(_title.Text) ? "ชื่อชุดสอบ" : _title.Text.Trim();
        _headerPreviewT2.Text = string.IsNullOrWhiteSpace(_desc.Text) ? "คำอธิบายชุดสอบ" : _desc.Text.Trim().Replace("\r", " ").Replace("\n", " ");
    }

    private async Task LoadLogoPreviewAsync()
    {
        _logoPreview.Source = null;
        var has = _cur.Id != 0 && _cur.HasLogo;
        if (has && _api is not null)
        {
            var bytes = await _api.GetExamSetLogoAsync(_cur.Id);
            if (bytes is not null)
            {
                var bmp = new System.Windows.Media.Imaging.BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bmp.StreamSource = new System.IO.MemoryStream(bytes);
                bmp.EndInit();
                bmp.Freeze();
                _logoPreview.Source = bmp;
            }
        }
        _logoPlaceholder.Visibility = _logoPreview.Source is null ? Visibility.Visible : Visibility.Collapsed;
        _logoPlaceholder.Text = _cur.Id == 0 ? "บันทึกชุดก่อนถึงจะใส่โลโก้ได้" : "ยังไม่มีโลโก้";
        _logoPick.IsEnabled = _cur.Id != 0;
        _logoRemove.IsEnabled = _cur.Id != 0 && _cur.HasLogo;
    }

    private async Task PickLogoAsync()
    {
        if (_api is null || _cur.Id == 0) return;
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "รูปโลโก้|*.png;*.jpg;*.jpeg", Title = "เลือกโลโก้ (PNG / JPG ไม่เกิน 512 KB)" };
        if (dlg.ShowDialog() != true) return;
        var (ok, msg) = await _api.UploadExamSetLogoAsync(_cur.Id, dlg.FileName);
        if (!Ui.Report(ok, msg, "อัปโหลดโลโก้แล้ว")) return;
        _cur.HasLogo = true;
        await LoadLogoPreviewAsync();
    }

    private async Task RemoveLogoAsync()
    {
        if (_api is null || _cur.Id == 0) return;
        var (ok, msg) = await _api.DeleteExamSetLogoAsync(_cur.Id);
        if (!Ui.Report(ok, msg, "เอาโลโก้ออกแล้ว")) return;
        _cur.HasLogo = false;
        await LoadLogoPreviewAsync();
    }

    private void NewSet()
    {
        MarkSelected(0);
        LoadIntoForm(new ExamSetDto { Title = "", DurationMinutes = 60, ScoreVisibility = "Immediate", IsOwner = true }, new(), null);
        _title.Focus();
    }

    private async Task OpenSetAsync(int id)
    {
        if (_api is null) return;
        var d = await _api.GetExamSetAsync(id);
        if (d is null) { ToastService.Error("เปิดชุดสอบไม่สำเร็จ"); return; }
        MarkSelected(id);
        LoadIntoForm(d.Set, d.Sources, _sets.FirstOrDefault(s => s.Id == id));
    }

    private void MarkSelected(int id)
    {
        foreach (var b in _list.Children.OfType<Border>())
        {
            var on = b.Tag is ExamSetSummaryDto x && x.Id == id && id != 0;
            b.BorderThickness = new Thickness(on ? 2 : 1);
            b.SetResourceReference(Border.BorderBrushProperty, on ? "Brush.Border.Strong" : "Brush.Border.Default");
        }
    }

    private void LoadIntoForm(ExamSetDto s, List<ExamSourceDto> sources, ExamSetSummaryDto? summary)
    {
        _cur = s;
        _curSummary = summary;
        _title.Text = s.Title;
        _desc.Text = s.Description ?? "";
        _minutes.Text = s.DurationMinutes.ToString();
        _idLogin.IsChecked = s.IdentityMode == "RequireLogin";
        _idGuestInfo.IsChecked = s.IdentityMode == "GuestWithInfo";
        _idAnon.IsChecked = s.IdentityMode == "GuestAnonymous";
        _shuffleQ.IsChecked = s.ShuffleQuestions;
        _shuffleO.IsChecked = s.ShuffleOptions;
        _noBack.IsChecked = s.NoBacktrack;
        _visibility.SelectedIndex = s.ScoreVisibility switch { "Hidden" => 1, "AfterRelease" => 2, _ => 0 };
        _collect.IsChecked = s.CollectFilesOnEnd;
        _proctorResults.IsChecked = s.ProctorCanSeeResults;
        // เปลี่ยนได้เฉพาะเจ้าของชุดสอบ/Admin (Server ตอบ 403 ถ้าครูที่ได้รับแชร์เปลี่ยน)
        _proctorResults.IsEnabled = s.IsOwner;
        _proctorResults.ToolTip = s.IsOwner ? null : "เฉพาะเจ้าของชุดสอบหรือ Admin เปลี่ยนได้";
        _folder.Text = s.CollectFolder ?? "";
        _pattern.Text = s.CollectPattern ?? "";
        _showLogo.IsChecked = s.ShowLogo;
        SetHeaderColor(TryParseHex(s.HeaderColor, out _) ? s.HeaderColor!.ToUpperInvariant() : null);
        _ = LoadLogoPreviewAsync();

        _sources.Clear();
        _sourceRows.Children.Clear();
        foreach (var g in sources.Where(x => x.Kind == "Fixed").GroupBy(x => x.BankId))
            AddSource(new ExamSourceDto { Kind = "Fixed", BankId = g.Key }, g.Select(x => x.QuestionId ?? 0).ToList());
        foreach (var r in sources.Where(x => x.Kind == "Random")) AddSource(r);
        if (_sources.Count == 0) AddSource(null);

        var exists = s.Id != 0;
        _shareButton.IsEnabled = exists && s.IsOwner;
        _deleteButton.IsEnabled = exists && s.IsOwner;
        _openRoundButton.IsEnabled = exists;
        _editorHost.Content = _editorScroll;
    }

    private async void AddSource(ExamSourceDto? src, List<int>? fixedIds = null)
    {
        var row = new SourceRow { Loading = true };
        row.Bank = Ui.Combo(_banks.Cast<object>(), _banks.FirstOrDefault(b => b.Id == src?.BankId), 200, "Name");
        row.Category = Ui.Combo(Array.Empty<object>(), width: 130);
        row.Mode = Ui.Combo(Modes, width: 110);
        row.Count = Ui.Input("10", width: 56);
        row.Info = Ui.Caption("");
        row.Pick = Ui.Btn("เลือกข้อ…", async () => await PickAsync(row));
        row.Mode.SelectedIndex = src is null ? 0 : src.Kind == "Fixed" ? 2 : 1;
        if (src?.Kind == "Random") row.Count.Text = (src.PickCount ?? 1).ToString();
        if (fixedIds is not null) row.Fixed = fixedIds;
        var remove = Ui.Btn("✕", () =>
        {
            _sources.Remove(row);
            _sourceRows.Children.Remove(row.Root);
        });
        var line = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        foreach (var el in new FrameworkElement[] { row.Bank, row.Category, row.Mode, row.Count, row.Pick, row.Info, remove })
        {
            el.Margin = new Thickness(0, 0, 8, 4);
            el.VerticalAlignment = VerticalAlignment.Center;
            line.Children.Add(el);
        }
        row.Root = line;
        _sources.Add(row);
        _sourceRows.Children.Add(line);

        row.Bank.SelectionChanged += async (_, _) => await RefreshSourceAsync(row);
        row.Category.SelectionChanged += (_, _) => UpdateSourceInfo(row);
        row.Mode.SelectionChanged += (_, _) => UpdateSourceInfo(row);
        row.Count.TextChanged += (_, _) => UpdateSourceInfo(row);

        row.Loading = true;
        await RefreshSourceAsync(row, src?.Category);
        row.Loading = false;
        UpdateSourceInfo(row);
    }

    private async Task<List<ExamQuestionDto>> QuestionsOfAsync(int bankId)
    {
        if (_api is null) return new();
        if (!_bankQuestions.TryGetValue(bankId, out var list))
        {
            list = await _api.GetExamQuestionsAsync(bankId) ?? new();
            _bankQuestions[bankId] = list;
        }
        return list;
    }

    private async Task RefreshSourceAsync(SourceRow row, string? category = null)
    {
        if (row.Bank.SelectedItem is not ExamBankDto b) return;
        _bankQuestions.Remove(b.Id);
        var qs = await QuestionsOfAsync(b.Id);
        var cats = qs.Select(q => q.Category).Where(c => !string.IsNullOrWhiteSpace(c)).Distinct().OrderBy(c => c).ToList();
        row.Loading = true;
        row.Category.Items.Clear();
        row.Category.Items.Add("ทุกหมวด");
        foreach (var c in cats) row.Category.Items.Add(c!);
        row.Category.SelectedItem = category is not null && cats.Contains(category) ? category : "ทุกหมวด";
        row.Loading = false;
        UpdateSourceInfo(row);
    }

    private int PoolOf(SourceRow row)
    {
        if (row.Bank.SelectedItem is not ExamBankDto b || !_bankQuestions.TryGetValue(b.Id, out var qs)) return 0;
        var cat = row.Category.SelectedItem as string;
        return qs.Count(q => cat is null or "ทุกหมวด" || q.Category == cat);
    }

    private void UpdateSourceInfo(SourceRow row)
    {
        if (row.Loading) return;
        var mode = row.Mode.SelectedIndex;
        row.Count.Visibility = mode == 1 ? Visibility.Visible : Visibility.Collapsed;
        row.Pick.Visibility = mode == 2 ? Visibility.Visible : Visibility.Collapsed;
        row.Category.Visibility = mode == 2 ? Visibility.Collapsed : Visibility.Visible;
        var pool = PoolOf(row);
        row.Info.Text = mode switch
        {
            0 => $"ใช้ทั้ง {pool} ข้อ",
            1 => $"สุ่ม {row.Count.Text} ข้อ จาก {pool} ข้อ",
            _ => $"เลือกไว้ {row.Fixed.Count} ข้อ"
        };
    }

    private async Task PickAsync(SourceRow row)
    {
        if (row.Bank.SelectedItem is not ExamBankDto b) return;
        var qs = await QuestionsOfAsync(b.Id);
        var picked = await ExamDialog<List<int>>.ShowAsync(this, new QuestionPickerDialog(qs, row.Fixed));
        if (picked is null) return;
        row.Fixed = picked;
        UpdateSourceInfo(row);
    }

    private string IdentityKey => _idGuestInfo.IsChecked == true ? "GuestWithInfo" : _idAnon.IsChecked == true ? "GuestAnonymous" : "RequireLogin";

    private async Task<int?> SaveAsync()
    {
        if (_api is null) return null;
        if (string.IsNullOrWhiteSpace(_title.Text)) { ToastService.Error("ต้องตั้งชื่อชุดสอบ"); return null; }
        if (!int.TryParse(_minutes.Text, out var minutes)) { ToastService.Error("เวลาสอบต้องเป็นตัวเลข"); return null; }

        var sources = new List<ExamSourceDto>();
        foreach (var r in _sources)
        {
            if (r.Bank.SelectedItem is not ExamBankDto b) { ToastService.Error("เลือกคลังโจทย์ของทุกแถวแหล่งโจทย์ (หรือลบแถวที่ไม่ใช้)"); return null; }
            var cat = r.Category.SelectedItem as string;
            var category = cat is null or "ทุกหมวด" ? null : cat;
            switch (r.Mode.SelectedIndex)
            {
                case 0:
                    var pool = PoolOf(r);
                    if (pool == 0) { ToastService.Error($"คลัง \"{b.Name}\" ไม่มีโจทย์ในหมวดที่เลือก"); return null; }
                    sources.Add(new ExamSourceDto { Kind = "Random", BankId = b.Id, Category = category, PickCount = pool });
                    break;
                case 1:
                    if (!int.TryParse(r.Count.Text, out var n) || n < 1) { ToastService.Error("จำนวนข้อที่สุ่มต้องเป็นตัวเลข ≥ 1"); return null; }
                    sources.Add(new ExamSourceDto { Kind = "Random", BankId = b.Id, Category = category, PickCount = n });
                    break;
                default:
                    if (r.Fixed.Count == 0) { ToastService.Error($"ยังไม่ได้เลือกข้อจากคลัง \"{b.Name}\""); return null; }
                    foreach (var qid in r.Fixed) sources.Add(new ExamSourceDto { Kind = "Fixed", BankId = b.Id, QuestionId = qid });
                    break;
            }
        }

        var s = new ExamSetDto
        {
            Id = _cur.Id,
            Title = _title.Text.Trim(),
            Description = _desc.Text,
            DurationMinutes = minutes,
            IdentityMode = IdentityKey,
            ScoreVisibility = _visibility.SelectedIndex switch { 1 => "Hidden", 2 => "AfterRelease", _ => "Immediate" },
            ShuffleQuestions = _shuffleQ.IsChecked == true,
            ShuffleOptions = _shuffleO.IsChecked == true,
            NoBacktrack = _noBack.IsChecked == true,
            CollectFilesOnEnd = false, // พักไว้ (ดูคอมเมนต์ที่ส่วน "ตอนหมดเวลา")
            ProctorCanSeeResults = _proctorResults.IsChecked == true,
            ShowLogo = _showLogo.IsChecked == true,
            HeaderColor = _headerColor,
            CollectFolder = _folder.Text,
            CollectPattern = _pattern.Text
        };
        var (ok, msg, id) = await _api.SaveExamSetAsync(s, sources);
        if (!Ui.Report(ok, msg, "บันทึกชุดสอบแล้ว")) return null;
        await ReloadAsync(id);
        return id;
    }

    private async Task ShareAsync()
    {
        if (_api is null || _curSummary is null) return;
        var names = await ExamDialog<List<string>>.ShowAsync(this, new ShareSetDialog(_api, _curSummary));
        if (names is null) return;
        var (ok, msg) = await _api.ShareExamSetAsync(_curSummary.Id, names);
        if (Ui.Report(ok, msg, "แก้รายชื่อแชร์แล้ว")) await ReloadAsync(_curSummary.Id);
    }

    private async Task DeleteAsync()
    {
        if (_api is null || _cur.Id == 0) return;
        if (!Ui.Confirm($"ลบชุดสอบ \"{_cur.Title}\"?\n(ชุดที่เคยเปิดรอบสอบแล้วลบไม่ได้ เก็บไว้เพื่อผลสอบ)", "ลบชุดสอบ", this, "ลบชุด", danger: true)) return;
        var (ok, msg) = await _api.DeleteExamSetAsync(_cur.Id);
        if (!Ui.Report(ok, msg, "ลบชุดสอบแล้ว")) return;
        _cur = new ExamSetDto();
        _editorHost.Content = _hint;
        await ReloadAsync();
    }

    /// <summary>บันทึกก่อน (ถ้ามีการแก้) แล้วเปิด dialog เปิดรอบ · สำเร็จ = ไปหน้าคุมสอบ</summary>
    private async Task OpenRoundAsync()
    {
        if (_api is null) return;
        var id = await SaveAsync();
        if (id is null) return;
        var round = await ExamDialog<ExamRoundDto>.ShowAsync(this,
            new CreateRoundDialog(_api, _sets, _getClients(), id));
        if (round is null) return;
        ToastService.Success($"เปิดรอบสอบ \"{round.Title}\" แล้ว (รอเริ่ม)");
        RoundCreated?.Invoke(round.Id);
    }

    /// <summary>เปิดรอบสำเร็จ (ส่ง id รอบ) - DashboardWindow พาไปหน้าคุมสอบ</summary>
    public event Action<int>? RoundCreated;
}
