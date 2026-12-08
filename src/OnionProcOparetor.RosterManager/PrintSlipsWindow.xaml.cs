using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using OnionProcOparetor.RosterManager.Models;
using OnionProcOparetor.RosterManager.Services;

namespace OnionProcOparetor.RosterManager;

/// <summary>
/// P2-R2b: หน้าออกใบรหัสผ่าน (r12) · 2 โหมด
///  - โหมด "ออกใหม่" (<see cref="OpenReissue"/>): ยังไม่มีรหัส · เลือก "ใคร" · กด ออกรหัสและพิมพ์ / ออกรหัสแล้วปิด /
///    บันทึก PDF = รีเซ็ตรหัสทีละคนผ่าน endpoint รายคนเดิม แล้วได้รหัสใหม่ในหน่วยความจำ
///  - โหมด "มีรหัสในมือแล้ว" (constructor รับ slips · หลังนำเข้า/รีเซ็ต): ไม่มีส่วน "ใคร" และกล่องแดง ปุ่มหลักคือ "พิมพ์"
/// ระบบเก็บรหัสแบบ hash จึงพิมพ์รหัสเดิมซ้ำไม่ได้ - ปิดหน้านี้ทั้งที่มีรหัสในมือแต่ยังไม่พิมพ์/บันทึก จะถามยืนยัน
/// ตัวอย่างอยู่ใน PrintSlipsWindow.Preview.cs (ซูม/เลื่อน/ลาก) · PDF อยู่ใน PrintSlipsWindow.Pdf.cs
/// </summary>
public partial class PrintSlipsWindow : Window
{
    // A4 ที่ 96 DPI (8.27in x 11.69in)
    internal const double PageWidth = 793.92;
    internal const double PageHeight = 1122.24;
    private const double PageMargin = 28;
    private const string MaskedPassword = "••••••";

    private readonly ApiClient? _api;
    private List<PasswordSlipDto> _slips;
    private bool _reissueMode;
    private IReadOnlyList<StudentDto> _scopeAll = Array.Empty<StudentDto>();
    private IReadOnlyList<StudentDto> _scopeNew = Array.Empty<StudentDto>();
    private string _scopeTitle = string.Empty;
    private bool _ready;
    private bool _delivered;     // พิมพ์หรือบันทึก PDF แล้วอย่างน้อยหนึ่งครั้ง
    private bool _allowClose;
    private readonly System.Windows.Threading.DispatcherTimer _footerDebounce;

    /// <summary>จำนวนคนที่ถูกรีเซ็ตรหัสจริงในหน้านี้ (โหมดออกใหม่) - ผู้เรียกใช้ตัดสินว่าต้องโหลดรายชื่อใหม่ไหม</summary>
    public int ResetCount { get; private set; }

    /// <summary>โหมดมีรหัสในมือแล้ว (หลังนำเข้า/รีเซ็ต) - R2a/วิซาร์ดนำเข้าเรียกตัวนี้</summary>
    public PrintSlipsWindow(List<PasswordSlipDto> slips) : this(slips, null, false)
    {
    }

    private PrintSlipsWindow(List<PasswordSlipDto> slips, ApiClient? api, bool reissueMode)
    {
        InitializeComponent();
        _api = api;
        _reissueMode = reissueMode;
        _slips = SortSlips(slips);

        _footerDebounce = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _footerDebounce.Tick += (_, _) => { _footerDebounce.Stop(); RebuildPreview(this, new RoutedEventArgs()); };

        Closing += PrintSlipsWindow_Closing;
        _ready = true;
        ApplyMode();
        RebuildPreview(this, new RoutedEventArgs());
    }

    /// <summary>
    /// เปิดหน้าออกใบรหัสใหม่ (โหมดออกใหม่) · คืน true ถ้ามีการรีเซ็ตรหัสจริงอย่างน้อย 1 คน (ผู้เรียกควรโหลดรายชื่อใหม่)
    /// <paramref name="scopeAll"/> = ทั้งห้อง/ทั้งชุดที่เลือก · <paramref name="scopeNeverLoggedIn"/> = ย่อยของชุดนั้นที่ LastLoginAt == null
    /// <paramref name="title"/> = ชื่อชุดทั้งหมดที่โชว์เป็นตัวเลือกแรก เช่น "ม.1/1 ทั้งห้อง" (แสดงต่อท้ายด้วย "(N คน)")
    /// </summary>
    public static bool OpenReissue(Window? owner, ApiClient api, IReadOnlyList<StudentDto> scopeAll,
        IReadOnlyList<StudentDto> scopeNeverLoggedIn, string title)
    {
        var window = new PrintSlipsWindow(new List<PasswordSlipDto>(), api, reissueMode: true) { Owner = owner };
        window.SetScopes(scopeAll, scopeNeverLoggedIn, title);
        window.ShowDialog();
        return window.ResetCount > 0;
    }

    private void SetScopes(IReadOnlyList<StudentDto> all, IReadOnlyList<StudentDto> neverLoggedIn, string title)
    {
        _scopeAll = all;
        _scopeNew = neverLoggedIn;
        _scopeTitle = title;
        ScopeAllTitle.Text = $"{title} ({all.Count} คน)";
        ScopeNewTitle.Text = $"ยังไม่เคยล็อกอิน ({neverLoggedIn.Count} คน)";
        ScopeNewRadio.IsEnabled = neverLoggedIn.Count > 0;
        // ค่าเริ่มต้น = กระทบน้อยสุด ถ้ามีคนที่ยังไม่เคยล็อกอิน
        _ready = false;
        if (neverLoggedIn.Count > 0) ScopeNewRadio.IsChecked = true; else ScopeAllRadio.IsChecked = true;
        _ready = true;
        OnScopeChanged();
    }

    private IReadOnlyList<StudentDto> CurrentScope => ScopeNewRadio.IsChecked == true ? _scopeNew : _scopeAll;

    private void Scope_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        OnScopeChanged();
    }

    private void OnScopeChanged()
    {
        if (!_reissueMode) return;
        var scope = CurrentScope;
        // ตัวอย่างโหมดออกใหม่ใช้รหัสปิดบัง (รหัสจริงยังไม่ถูกออก)
        _slips = SortSlips(scope.Select(s => new PasswordSlipDto
        {
            StudentCode = s.StudentCode, FullName = s.FullName, ClassName = s.ClassName,
            SchoolEmail = s.SchoolEmail, Password = MaskedPassword
        }).ToList());
        ApplyMode();
        RebuildPreview(this, new RoutedEventArgs());
    }

    private static List<PasswordSlipDto> SortSlips(List<PasswordSlipDto> slips) => slips
        .OrderBy(s => s.ClassName, StringComparer.OrdinalIgnoreCase)
        .ThenBy(s => s.StudentCode, StringComparer.Ordinal)
        .ToList();

    /// <summary>ปรับหน้าตาตามโหมด: ออกใหม่ = มี "ใคร" + กล่องแดง + ออกรหัสแล้วปิด · มีรหัสแล้ว = ปุ่มหลัก "พิมพ์"</summary>
    private void ApplyMode()
    {
        var reissue = _reissueMode;
        WhoPanel.Visibility = reissue ? Visibility.Visible : Visibility.Collapsed;
        WarnBox.Visibility = reissue ? Visibility.Visible : Visibility.Collapsed;
        IssueCloseButton.Visibility = reissue ? Visibility.Visible : Visibility.Collapsed;
        PrintButton.Content = reissue ? "ออกรหัสและพิมพ์" : "พิมพ์";
        HeadingText.Text = reissue ? "ออกใบรหัสผ่าน" : "ใบรหัสผ่าน";

        if (reissue)
        {
            var count = CurrentScope.Count;
            SummaryText.Text = $"ใบรหัสผ่านใหม่ {count} ใบ · รหัสจะถูกสร้างตอนกดปุ่มด้านล่าง";
            WarnTitle.Text = $"กด \"ออกรหัสและพิมพ์\" = รีเซ็ตรหัส {count} คนทันที";
            var enabled = count > 0;
            PrintButton.IsEnabled = SaveAsPdfButton.IsEnabled = IssueCloseButton.IsEnabled = enabled;
        }
        else
        {
            SummaryText.Text = $"ใบรหัสผ่านทั้งหมด {_slips.Count} ใบ · พิมพ์ตอนนี้ เพราะหลังปิดหน้านี้จะดูรหัสไม่ได้อีก (เก็บแบบ hash ย้อนดูไม่ได้)";
            PrintButton.IsEnabled = SaveAsPdfButton.IsEnabled = _slips.Count > 0;
        }
    }

    private int PerPage => int.Parse((string)((ComboBoxItem)PerPageCombo.SelectedItem).Tag);

    private void PerPageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) => RebuildPreview(sender, e);

    private void FooterTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_ready) return;
        _footerDebounce.Stop();
        _footerDebounce.Start();
    }

    /// <summary>แบ่งใบรหัสเป็นหน้า A4 - ถ้า "ขึ้นหน้าใหม่เมื่อเปลี่ยนห้อง" ติ๊กไว้ จะไม่ให้สองห้องปนกันในหน้าเดียว</summary>
    private List<List<PasswordSlipDto>> BuildPages()
    {
        var perPage = PerPage;
        var pages = new List<List<PasswordSlipDto>>();

        if (NewPagePerClassCheckBox.IsChecked == true)
        {
            foreach (var group in _slips.GroupBy(s => s.ClassName))
            {
                var buffer = group.ToList();
                for (var i = 0; i < buffer.Count; i += perPage)
                {
                    pages.Add(buffer.Skip(i).Take(perPage).ToList());
                }
            }
        }
        else
        {
            for (var i = 0; i < _slips.Count; i += perPage)
            {
                pages.Add(_slips.Skip(i).Take(perPage).ToList());
            }
        }

        return pages.Count == 0 ? new List<List<PasswordSlipDto>> { new() } : pages;
    }

    /// <summary>หน้ากระดาษหนึ่งหน้า (ดำบนขาวเสมอ ไม่ตามธีมมืดของแอป)</summary>
    private FrameworkElement BuildPageVisual(List<PasswordSlipDto> pageSlips, int pageNumber, int totalPages)
    {
        var classLabel = pageSlips.Count == 0 ? "" : pageSlips.Select(s => s.ClassName).Distinct().Count() == 1
            ? pageSlips[0].ClassName
            : "หลายห้อง";

        var root = new Grid { Width = PageWidth, Height = PageHeight, Background = Brushes.White };
        TextElement.SetForeground(root, Brushes.Black);
        if (TryFindResource("FontFamily.Primary") is FontFamily family)
        {
            TextElement.SetFontFamily(root, family);
        }

        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new Grid { Margin = new Thickness(PageMargin, PageMargin, PageMargin, 6) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock { Text = "โรงเรียน · ห้องคอมพิวเตอร์", FontSize = 11, Foreground = Brushes.DimGray });
        var pageLabel = new TextBlock { Text = $"{classLabel} · หน้า {pageNumber}/{totalPages}", FontSize = 11, Foreground = Brushes.DimGray };
        Grid.SetColumn(pageLabel, 1);
        header.Children.Add(pageLabel);
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        var perPage = PerPage;
        var grid = new UniformGrid { Columns = perPage >= 16 ? 4 : 2, Rows = perPage == 16 ? 4 : 5, Margin = new Thickness(PageMargin, 0, PageMargin, 0) };
        foreach (var slip in pageSlips)
        {
            grid.Children.Add(BuildSlipVisual(slip));
        }
        Grid.SetRow(grid, 1);
        root.Children.Add(grid);

        var footer = new TextBlock
        {
            Text = "ตัดตามเส้นประ",
            FontSize = 9,
            Foreground = Brushes.DimGray,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 10)
        };
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);

        return root;
    }

    private FrameworkElement BuildSlipVisual(PasswordSlipDto slip)
    {
        var stack = new StackPanel { Margin = new Thickness(8, 5, 8, 5) };
        stack.Children.Add(new TextBlock { Text = slip.FullName, FontSize = 12, FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis });
        stack.Children.Add(new TextBlock
        {
            Text = $"รหัสนักเรียน {slip.StudentCode} · {slip.ClassName}",
            FontSize = 11,
            Margin = new Thickness(0, 1, 0, 0)
        });
        stack.Children.Add(new TextBlock
        {
            Text = string.IsNullOrEmpty(slip.SchoolEmail)
                ? $"ล็อกอินด้วย: {slip.StudentCode}"
                : $"ล็อกอินด้วย: {slip.StudentCode} หรือ {slip.SchoolEmail}",
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 1, 0, 0)
        });

        var pwRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 3) };
        pwRow.Children.Add(new TextBlock { Text = "รหัสผ่านเริ่มต้น ", FontSize = 11, VerticalAlignment = VerticalAlignment.Center });
        pwRow.Children.Add(new Border
        {
            BorderBrush = Brushes.Black,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 1, 6, 1),
            Child = new TextBlock
            {
                Text = slip.Password,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 14,
                FontWeight = FontWeights.Bold
            }
        });
        stack.Children.Add(pwRow);

        stack.Children.Add(new TextBlock
        {
            Text = FooterTextBox.Text,
            FontSize = 10,
            Foreground = Brushes.DimGray,
            TextWrapping = TextWrapping.Wrap
        });

        // เส้นประรอบใบ (ตรงกับข้อความ "ตัดตามเส้นประ")
        var cell = new Grid { Margin = new Thickness(1) };
        cell.Children.Add(new Rectangle
        {
            Stroke = Brushes.DimGray,
            StrokeThickness = 1,
            StrokeDashArray = new DoubleCollection { 4, 3 }
        });
        cell.Children.Add(stack);
        return cell;
    }

    // ==================== ปุ่ม ====================

    /// <summary>โหมดออกใหม่: รีเซ็ตรหัสทีละคนผ่าน endpoint รายคนเดิม · สำเร็จ = ได้รหัสจริงในมือ แล้วหน้านี้สลับเป็นโหมด "มีรหัสในมือแล้ว"</summary>
    private async Task<bool> ReissueAsync()
    {
        if (!_reissueMode || _api is null) return true;

        var targets = CurrentScope.ToList();
        SetBusy(true);
        var slips = new List<PasswordSlipDto>();
        var failures = new List<string>();
        for (var i = 0; i < targets.Count; i++)
        {
            StatusText.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text.Secondary");
            StatusText.Text = $"กำลังรีเซ็ตรหัส {i + 1} / {targets.Count}…";
            var s = targets[i];
            var (success, message, password) = await _api.ResetPasswordAsync(s.Id);
            if (success && password is not null)
            {
                slips.Add(new PasswordSlipDto
                {
                    StudentCode = s.StudentCode, FullName = s.FullName, ClassName = s.ClassName,
                    SchoolEmail = s.SchoolEmail, Password = password
                });
            }
            else
            {
                failures.Add($"{s.StudentCode}: {message}");
            }
        }

        SetBusy(false);
        ResetCount += slips.Count;

        if (slips.Count == 0)
        {
            StatusText.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Danger.Default");
            StatusText.Text = $"รีเซ็ตรหัสไม่สำเร็จ: {failures.FirstOrDefault()}";
            return false;
        }

        _slips = SortSlips(slips);
        _reissueMode = false;
        ApplyMode();
        RebuildPreview(this, new RoutedEventArgs());

        if (failures.Count > 0)
        {
            StatusText.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Status.Warning");
            StatusText.Text = $"รีเซ็ตสำเร็จ {slips.Count} คน · ล้มเหลว {failures.Count} คน ({failures[0]})";
        }
        else
        {
            StatusText.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Status.Online");
            StatusText.Text = $"รีเซ็ตรหัส {slips.Count} คนแล้ว";
        }

        return true;
    }

    private void SetBusy(bool busy)
    {
        PrintButton.IsEnabled = SaveAsPdfButton.IsEnabled = IssueCloseButton.IsEnabled = !busy;
        WhoPanel.IsEnabled = !busy;
    }

    private async void PrintButton_Click(object sender, RoutedEventArgs e)
    {
        // ปุ่ม "ออกรหัสและพิมพ์" = รีเซ็ตแล้วพิมพ์ต่อทันที (กล่องแดงเตือนอยู่ข้างๆ แล้ว) · ถ้าครูยกเลิกกล่องพิมพ์
        // รหัสยังอยู่ในหน้านี้ กดพิมพ์/บันทึก PDF ซ้ำได้
        if (!await ReissueAsync()) return;
        PrintNow();
    }

    private async void SavePdfButton_Click(object sender, RoutedEventArgs e)
    {
        if (_reissueMode && !ConfirmWindow.Ask(this, "ออกรหัสใหม่แล้วบันทึก PDF?",
                $"จะรีเซ็ตรหัส {CurrentScope.Count} คนทันที แล้วบันทึกรหัสใหม่เป็นไฟล์ PDF\nรหัสเดิมของคนเหล่านี้จะใช้ไม่ได้",
                "ออกรหัสและบันทึก", danger: true))
        {
            return;
        }

        if (!await ReissueAsync()) return;

        var dialog = new Microsoft.Win32.SaveFileDialog { FileName = "ใบรหัสผ่านนักเรียน.pdf", Filter = "PDF (*.pdf)|*.pdf" };
        if (dialog.ShowDialog() != true) return;
        SavePdf(dialog.FileName);
    }

    /// <summary>ออกรหัสโดยไม่พิมพ์ (ถามยืนยัน) แล้วปิด - รหัสใหม่ดูไม่ได้อีก</summary>
    private async void IssueCloseButton_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmWindow.Ask(this, "ออกรหัสแล้วปิดโดยไม่พิมพ์?",
                $"จะรีเซ็ตรหัส {CurrentScope.Count} คนทันที โดยไม่พิมพ์ใบ\nรหัสใหม่จะดูไม่ได้อีก (ระบบเก็บแบบเข้ารหัส) ถ้าใครไม่ได้รับรหัส ต้องออกรหัสใหม่อีกรอบ",
                "ออกรหัสแล้วปิด", danger: true))
        {
            return;
        }

        if (!await ReissueAsync()) return;
        ToastService.Success($"ออกรหัสใหม่ให้ {ResetCount} คนแล้ว (ไม่ได้พิมพ์)");
        _allowClose = true;
        Close();
    }

    /// <summary>"พิมพ์" เปิด PrintDialog ของ Windows · (บันทึก PDF ใช้ตัวเขียน PDF ของตัวเอง ดู PrintSlipsWindow.Pdf.cs)</summary>
    private void PrintNow()
    {
        try
        {
            var printDialog = new PrintDialog();
            if (printDialog.ShowDialog() != true)
            {
                return;
            }

            var pages = BuildPages();
            var document = new FixedDocument();
            document.DocumentPaginator.PageSize = new Size(PageWidth, PageHeight);

            for (var i = 0; i < pages.Count; i++)
            {
                var pageContent = new PageContent();
                var fixedPage = new FixedPage { Width = PageWidth, Height = PageHeight };
                fixedPage.Children.Add(BuildPageVisual(pages[i], i + 1, pages.Count));
                ((IAddChild)pageContent).AddChild(fixedPage);
                document.Pages.Add(pageContent);
            }

            printDialog.PrintDocument(document.DocumentPaginator, "ใบรหัสผ่านนักเรียน");
            _delivered = true;
            StatusText.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Status.Online");
            StatusText.Text = $"ส่งพิมพ์แล้ว ({pages.Count} หน้า)";
        }
        catch (Exception ex)
        {
            StatusText.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Danger.Default");
            StatusText.Text = $"พิมพ์ไม่สำเร็จ: {ex.Message}";
        }
    }

    /// <summary>ปิดทั้งที่มีรหัสในมือแต่ยังไม่ได้พิมพ์/บันทึก PDF = ถามยืนยัน (รหัสจะหายไปเลย)</summary>
    private void PrintSlipsWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_allowClose || _reissueMode || _delivered || _slips.Count == 0) return;
#if DEBUG
        if (DebugNoConfirmClose) return;
#endif

        if (!ConfirmWindow.Ask(this, "ปิดโดยยังไม่พิมพ์?",
                $"ใบรหัสผ่าน {_slips.Count} ใบยังไม่ได้พิมพ์หรือบันทึก PDF · ปิดแล้วจะดูรหัสไม่ได้อีก ต้องออกรหัสใหม่",
                "ปิดโดยไม่พิมพ์", danger: true))
        {
            e.Cancel = true;
        }
    }

#if DEBUG
    /// <summary>โหมดจับภาพ: ปิดโดยไม่ถามยืนยัน (ไม่งั้น Shutdown ค้างที่กล่องยืนยัน)</summary>
    internal static bool DebugNoConfirmClose { get; set; }

    internal static PrintSlipsWindow CreateReissueForCapture(ApiClient api, IReadOnlyList<StudentDto> all,
        IReadOnlyList<StudentDto> never, string title, bool selectAll)
    {
        DebugNoConfirmClose = true;
        var w = new PrintSlipsWindow(new List<PasswordSlipDto>(), api, reissueMode: true);
        w.SetScopes(all, never, title);
        if (selectAll) w.ScopeAllRadio.IsChecked = true;
        return w;
    }

    /// <summary>ทดสอบโหมดออกใหม่โดยไม่ต้องคลิก/ไม่เปิดกล่องยืนยัน: action = close | print(บันทึก PDF แทนพิมพ์จริง) | pdf</summary>
    internal async Task<bool> DebugRunAsync(string action, string? pdfPath, string? dumpPath)
    {
        if (!await ReissueAsync()) return false;
        if (dumpPath is not null)
        {
            System.IO.File.WriteAllText(dumpPath, System.Text.Json.JsonSerializer.Serialize(_slips));
        }

        if (action is "pdf" or "print" && pdfPath is not null)
        {
            SavePdf(pdfPath);
        }

        _allowClose = true;
        return true;
    }
#endif
}
