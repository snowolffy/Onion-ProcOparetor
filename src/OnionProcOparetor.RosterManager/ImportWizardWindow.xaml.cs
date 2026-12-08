using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Microsoft.Win32;
using OnionProcOparetor.RosterManager.Models;
using OnionProcOparetor.RosterManager.Services;

namespace OnionProcOparetor.RosterManager;

/// <summary>P2-R2b: วิซาร์ดนำเข้ารายชื่อ 3 ขั้น (r9 เลือกไฟล์ / r10 ตรวจข้อมูล / r11 ตั้งรหัสผ่าน)
/// ใช้ API นำเข้าเดิม (read-file, dry-run, commit) ทุกอย่าง - ไม่มีการเปลี่ยนฝั่ง Server</summary>
public partial class ImportWizardWindow : Window
{
    private const string NoneOption = "(ไม่ใช้)";

    private readonly ApiClient _api;
    private string _csvText = string.Empty;
    private string[] _csvHeader = Array.Empty<string>();
    private ImportSummaryDto? _lastDryRun;
    private byte[]? _xlsxBytes;       // ไฟล์ .xlsx ที่เลือก (ส่งให้ Server แปลงเป็น CSV ทุกครั้งที่เปลี่ยนชีต)
    private string _fileName = string.Empty;
    private bool _loadingSheets;
    private bool _loadingMapping;
    private bool _fileLoaded;
    private int _step = 1;
    private int _dryRunVersion;
    private string _chipFilter = "all";

    /// <summary>ใบรหัสผ่านที่นำเข้าสำเร็จ (เฉพาะแถว "New" ที่มี GeneratedPassword) - RosterWindow เอาไปเก็บเป็น
    /// "ชุดล่าสุด" ถ้ามี · ปุ่ม "นำเข้าอย่างเดียว" จะล้างรายการนี้ (รหัสต้องดูไม่ได้อีก)</summary>
    public List<PasswordSlipDto> ImportedSlips { get; } = new();

    public ImportWizardWindow(ApiClient api)
    {
        InitializeComponent();
        _api = api;
        UpdateStepUi();
    }

    // ==================== โครงขั้นตอน ====================

    private void SetStep(int step)
    {
        _step = step;
        UpdateStepUi();
    }

    private void UpdateStepUi()
    {
        Step1Panel.Visibility = _step == 1 ? Visibility.Visible : Visibility.Collapsed;
        Step2Panel.Visibility = _step == 2 ? Visibility.Visible : Visibility.Collapsed;
        Step3Panel.Visibility = _step == 3 ? Visibility.Visible : Visibility.Collapsed;

        StyleStepDot(Step1Dot, Step1Num, Step1Label, 1);
        StyleStepDot(Step2Dot, Step2Num, Step2Label, 2);
        StyleStepDot(Step3Dot, Step3Num, Step3Label, 3);

        BackButton.Visibility = _step > 1 ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.Visibility = _step == 1 ? Visibility.Visible : Visibility.Collapsed;
        NewFileButton.Visibility = _step == 2 ? Visibility.Visible : Visibility.Collapsed;
        NextButton.Visibility = _step <= 2 ? Visibility.Visible : Visibility.Collapsed;
        ImportOnlyButton.Visibility = _step == 3 && IsRandomMode ? Visibility.Visible : Visibility.Collapsed;
        ImportPrintButton.Visibility = _step == 3 ? Visibility.Visible : Visibility.Collapsed;
        ImportPrintButton.Content = IsRandomMode ? "นำเข้า แล้วพิมพ์ใบรหัส" : "นำเข้า";

        if (_step == 1)
        {
            NextButton.IsEnabled = _fileLoaded;
            NextButton.Content = "ถัดไป";
        }
        else if (_step == 2)
        {
            UpdateNextButtonStep2();
        }
    }

    /// <summary>จุดกลมของหัวขั้น: ขั้นปัจจุบัน = สีเน้นทึบ · ขั้นที่ผ่านแล้ว = ✓ · ขั้นข้างหน้า = เส้นขอบเทา</summary>
    private void StyleStepDot(Border dot, TextBlock num, TextBlock label, int index)
    {
        var done = index < _step;
        var current = index == _step;
        num.Text = done ? "✓" : index.ToString();
        dot.SetResourceReference(Border.BackgroundProperty, done || current ? "Brush.Accent.Default" : "Brush.Background.Sunken");
        dot.SetResourceReference(Border.BorderBrushProperty, done || current ? "Brush.Accent.Default" : "Brush.Border.Strong");
        dot.BorderThickness = new Thickness(1);
        num.SetResourceReference(TextBlock.ForegroundProperty, done || current ? "Brush.Accent.OnAccent" : "Brush.Text.Secondary");
        label.SetResourceReference(TextBlock.ForegroundProperty, current ? "Brush.Text.Primary" : "Brush.Text.Secondary");
        label.FontWeight = current ? FontWeights.Bold : FontWeights.Normal;
    }

    private bool IsRandomMode => Random6Radio.IsChecked == true;

    private void BackButton_Click(object sender, RoutedEventArgs e) => SetStep(Math.Max(1, _step - 1));

    private void CancelButton_Click(object sender, RoutedEventArgs e) => Close();

    private async void NextButton_Click(object sender, RoutedEventArgs e)
    {
        if (_step == 1)
        {
            if (_fileLoaded)
            {
                SetStep(2);
                if (_lastDryRun is null) await RunDryRunAsync();
            }
        }
        else if (_step == 2)
        {
            GoToStep3();
        }
    }

    // ==================== ขั้น 1: เลือกไฟล์ ====================

    private void DropZone_DragEnter(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        DropZoneOutline.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Brush.Accent.Default");
        e.Handled = true;
    }

    private void DropZone_DragLeave(object sender, DragEventArgs e) =>
        DropZoneOutline.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Brush.Border.Strong");

    private async void DropZone_Drop(object sender, DragEventArgs e)
    {
        DropZone_DragLeave(sender, e);
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
        {
            await LoadFileAsync(files[0]);
        }
    }

    private async void ChooseFileButton_Click(object sender, RoutedEventArgs e) => await PickFileAsync();

    private async void NewFileButton_Click(object sender, RoutedEventArgs e) => await PickFileAsync();

    private async Task PickFileAsync()
    {
        var dialog = new OpenFileDialog { Filter = "Excel / CSV|*.xlsx;*.csv;*.txt|Excel (*.xlsx)|*.xlsx|CSV (*.csv)|*.csv|All files (*.*)|*.*" };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        await LoadFileAsync(dialog.FileName);
    }

    /// <summary>โหลดไฟล์ (.xlsx ให้ Server แปลงเป็น CSV · .csv อ่านตรง) แล้วข้ามไปขั้น 2 พร้อมตรวจให้เลย</summary>
    private async Task LoadFileAsync(string path)
    {
        _fileName = Path.GetFileName(path);
        _xlsxBytes = null;
        _fileLoaded = false;
        _lastDryRun = null;
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".xls")
        {
            ShowFileError("ไฟล์ .xls (Excel เก่า) ไม่รองรับ · เปิดใน Excel แล้ว Save As เป็น .xlsx");
            return;
        }

        try
        {
            if (ext == ".xlsx")
            {
                _xlsxBytes = File.ReadAllBytes(path);
            }
            else
            {
                _csvText = File.ReadAllText(path);
            }
        }
        catch (Exception ex)
        {
            ShowFileError($"อ่านไฟล์ไม่สำเร็จ: {ex.Message}");
            return;
        }

        if (_xlsxBytes is not null)
        {
            ChooseFileButton.IsEnabled = false;
            var ok = await LoadXlsxAsync(null);
            ChooseFileButton.IsEnabled = true;
            if (!ok) return;
        }
        else
        {
            SheetPanel.Visibility = Visibility.Collapsed;
            if (!ApplyCsv()) return;
        }

        _fileLoaded = true;
        ChosenFileText.Text = string.Empty;
        SetStep(2);
        await RunDryRunAsync();
    }

    private void ShowFileError(string message)
    {
        ChosenFileText.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Danger.Default");
        ChosenFileText.Text = message;
        _step = 1;
        UpdateStepUi();
    }

    /// <summary>ให้ Server อ่าน .xlsx (ชีตที่เลือก หรือชีตแรกที่ไม่ใช่ "คำอธิบาย") แล้วใช้ข้อความ CSV ที่ได้ต่อจากขั้นเดิม</summary>
    private async Task<bool> LoadXlsxAsync(string? sheet)
    {
        var (success, result, error) = await _api.ReadImportFileAsync(_xlsxBytes!, sheet);
        if (!success || result is null)
        {
            ShowFileError(error ?? "อ่านไฟล์ Excel ไม่สำเร็จ");
            return false;
        }

        _csvText = result.CsvText;
        _loadingSheets = true;
        SheetCombo.ItemsSource = result.Sheets;
        SheetCombo.SelectedItem = result.Sheet;
        _loadingSheets = false;
        SheetPanel.Visibility = result.Sheets.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        return ApplyCsv();
    }

    private async void SheetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingSheets || _xlsxBytes is null || SheetCombo.SelectedItem is not string sheet) return;
        if (!await LoadXlsxAsync(sheet)) return;
        await RunDryRunAsync();
    }

    /// <summary>อ่านหัวคอลัมน์จาก _csvText แล้วเติมตัวเลือกจับคู่ · false = ไฟล์ใช้ไม่ได้ (ข้อความแจ้งที่หน้าขั้น 1)</summary>
    private bool ApplyCsv()
    {
        var lines = _csvText.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length < 2)
        {
            ShowFileError("ไฟล์นี้ต้องมีแถวหัวคอลัมน์ + ข้อมูลอย่างน้อย 1 แถว");
            return false;
        }

        _csvHeader = lines[0].Split(',').Select(h => h.Trim().Trim('"')).ToArray();
        var rowCount = lines.Skip(1).Count(l => l.Trim(',', ' ', '\r').Length > 0);

        FileNameText.Text = _fileName;
        RowCountText.Text = $"· {rowCount} แถว";

        PopulateColumnCombos();
        return true;
    }

#if DEBUG
    /// <summary>เครื่องมือจับภาพตรวจ UI: เลือกไฟล์แทนหน้าต่างเปิดไฟล์ แล้วไปขั้น step (2 หรือ 3) · filter = ชิปที่กด</summary>
    internal async Task DebugLoadAsync(string path, int step, string? filter = null, bool birthMode = false)
    {
        await LoadFileAsync(path);
        if (!_fileLoaded) return;
        if (filter is not null)
        {
            _chipFilter = filter;
            ApplyChipFilter();
        }

        if (step >= 3)
        {
            if (birthMode) BirthDateRadio.IsChecked = true;
            GoToStep3();
        }
    }

    /// <summary>ทดสอบปุ่มนำเข้าโดยไม่ต้องคลิก/ไม่เปิด dialog ยืนยัน · print=true จำลอง "นำเข้า แล้วพิมพ์" (เขียนรหัสลง dumpPath แทนเปิดหน้าพิมพ์)</summary>
    internal async Task<bool> DebugCommitAsync(bool print, string? dumpPath)
    {
        GoToStep3();
        var summary = await CommitCoreAsync();
        if (summary is null) return false;
        if (!print) ImportedSlips.Clear();
        if (dumpPath is not null)
        {
            File.WriteAllText(dumpPath, System.Text.Json.JsonSerializer.Serialize(ImportedSlips));
        }

        return true;
    }
#endif

    private async void SampleButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { FileName = "students-sample.xlsx", Filter = "Excel (*.xlsx)|*.xlsx" };
        if (dialog.ShowDialog() != true) return;

        var (bytes, error) = await _api.DownloadImportSampleAsync();
        if (bytes is null)
        {
            ShowFileError(error ?? "ดาวน์โหลดไม่สำเร็จ");
            return;
        }

        try
        {
            await File.WriteAllBytesAsync(dialog.FileName, bytes);
            ToastService.Success("บันทึกไฟล์ตัวอย่างแล้ว");
        }
        catch (Exception ex)
        {
            ShowFileError($"บันทึกไม่ได้: {ex.Message}");
        }
    }

    // ==================== ขั้น 2: จับคู่คอลัมน์ + ตรวจ ====================

    private void PopulateColumnCombos()
    {
        _loadingMapping = true;
        StudentCodeColumnCombo.ItemsSource = _csvHeader;
        FullNameColumnCombo.ItemsSource = _csvHeader;
        ClassNameColumnCombo.ItemsSource = _csvHeader;
        EmailColumnCombo.ItemsSource = _csvHeader.Prepend(NoneOption).ToArray();
        BirthDateColumnCombo.ItemsSource = _csvHeader.Prepend(NoneOption).ToArray();

        StudentCodeColumnCombo.SelectedIndex = GuessColumn(["student_id", "studentid", "id", "code", "รหัส", "รหัสนักเรียน", "เลขประจำตัว"]);
        FullNameColumnCombo.SelectedIndex = GuessColumn(["name", "fullname", "full_name", "ชื่อ", "ชื่อ-สกุล", "ชื่อสกุล", "ชื่อ-นามสกุล"]);
        ClassNameColumnCombo.SelectedIndex = GuessColumn(["class", "classname", "class_name", "room", "ห้อง", "ชั้น", "ชั้น/ห้อง"]);

        var emailIndex = GuessColumn(["email", "mail", "schoolemail", "เมล", "อีเมล"], noDefault: true);
        EmailColumnCombo.SelectedIndex = emailIndex >= 0 ? emailIndex + 1 : 0;

        var birthIndex = GuessColumn(["birth", "birthdate", "dob", "วันเกิด"], noDefault: true);
        BirthDateColumnCombo.SelectedIndex = birthIndex >= 0 ? birthIndex + 1 : 0;
        _loadingMapping = false;
    }

    private int GuessColumn(string[] candidates, bool noDefault = false)
    {
        for (var i = 0; i < _csvHeader.Length; i++)
        {
            var header = _csvHeader[i];
            if (candidates.Any(c => string.Equals(header, c, StringComparison.OrdinalIgnoreCase)))
            {
                return i;
            }
        }

        for (var i = 0; i < _csvHeader.Length; i++)
        {
            var header = _csvHeader[i].ToLowerInvariant();
            if (candidates.Any(c => header.Contains(c.ToLowerInvariant())))
            {
                return i;
            }
        }

        return noDefault ? -1 : 0;
    }

    private static string? SelectedColumnOrNull(ComboBox combo) =>
        combo.SelectedItem as string is { } value && value != NoneOption ? value : null;

    private ImportStudentsRequest BuildRequest()
    {
        var passwordPolicy = Random6Radio.IsChecked == true ? 0 : BirthDateRadio.IsChecked == true ? 1 : 2;

        return new ImportStudentsRequest
        {
            CsvText = _csvText,
            StudentCodeColumn = (string)StudentCodeColumnCombo.SelectedItem,
            FullNameColumn = (string)FullNameColumnCombo.SelectedItem,
            EmailColumn = SelectedColumnOrNull(EmailColumnCombo),
            ClassNameColumn = (string)ClassNameColumnCombo.SelectedItem,
            BirthDateColumn = SelectedColumnOrNull(BirthDateColumnCombo),
            DuplicatePolicy = DuplicatePolicyCombo.SelectedIndex == 1 ? 1 : 0,
            PasswordPolicy = passwordPolicy,
            FixedPassword = SameForAllRadio.IsChecked == true ? FixedPasswordBox.Text.Trim() : null,
            ForceChangePasswordOnFirstLogin = ForceChangeCheckBox.IsChecked == true
        };
    }

    private async void Mapping_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingMapping || _step != 2 || e.OriginalSource != sender) return;
        await RunDryRunAsync();
    }

    /// <summary>ตรวจไฟล์ (dry-run) ตามการจับคู่ปัจจุบัน - เรียกอัตโนมัติเมื่อเข้าขั้น 2 / เปลี่ยนชีต / เปลี่ยนการจับคู่
    /// (ไม่มีปุ่ม "ตรวจ" แยกแล้ว) · ใช้เลขรุ่นทิ้งผลของคำขอเก่าที่ตอบช้ากว่า</summary>
    private async Task RunDryRunAsync()
    {
        if (StudentCodeColumnCombo.SelectedItem is null || FullNameColumnCombo.SelectedItem is null || ClassNameColumnCombo.SelectedItem is null)
        {
            return;
        }

        var version = ++_dryRunVersion;
        CheckingText.Visibility = Visibility.Visible;
        NextButton.IsEnabled = false;
        var (success, summary, error) = await _api.ImportDryRunAsync(BuildRequest());
        if (version != _dryRunVersion) return;
        CheckingText.Visibility = Visibility.Collapsed;

        if (!success || summary is null)
        {
            ToastService.Error(error ?? "ตรวจไฟล์ไม่สำเร็จ");
            return;
        }

        _lastDryRun = summary;
        var all = summary.Rows.Count;
        var skip = summary.DuplicateSkipCount;
        ChipAll.Content = $"ทั้งหมด {all}";
        ChipNew.Content = $"ใหม่ {summary.NewCount}";
        ChipUpdate.Content = $"อัปเดต {summary.DuplicateUpdateCount}";
        ChipSkip.Content = $"ข้าม {skip}";
        ChipSkip.Visibility = skip > 0 ? Visibility.Visible : Visibility.Collapsed;
        ChipError.Content = $"มีปัญหา {summary.ErrorCount}";
        if (_chipFilter == "skip" && skip == 0) _chipFilter = "all";
        ApplyChipFilter();
        UpdateNextButtonStep2();
    }

    private void UpdateNextButtonStep2()
    {
        if (_lastDryRun is null)
        {
            NextButton.IsEnabled = false;
            NextButton.Content = "ถัดไป";
            return;
        }

        var importable = _lastDryRun.NewCount + _lastDryRun.DuplicateUpdateCount;
        NextButton.Content = $"ถัดไป ({importable} คน)";
        NextButton.IsEnabled = importable > 0 && CheckingText.Visibility != Visibility.Visible;
    }

    private void Chip_Click(object sender, RoutedEventArgs e)
    {
        _chipFilter = (string)((ToggleButton)sender).Tag;
        ApplyChipFilter();
    }

    /// <summary>ชิป = ตัวกรองตาราง (เลือกได้ทีละอัน) · กดชิปเดิมซ้ำจะกลับเป็น "ทั้งหมด"</summary>
    private void ApplyChipFilter()
    {
        if (_lastDryRun is null) return;
        var chips = new (ToggleButton Chip, string Key)[]
        {
            (ChipAll, "all"), (ChipNew, "new"), (ChipUpdate, "update"), (ChipSkip, "skip"), (ChipError, "error")
        };
        foreach (var (chip, key) in chips)
        {
            chip.IsChecked = key == _chipFilter;
        }

        Func<ImportRowResultDto, bool> predicate = _chipFilter switch
        {
            "new" => r => r.Result == "New",
            "update" => r => r.Result == "DuplicateUpdate",
            "skip" => r => r.Result == "DuplicateSkip",
            "error" => r => r.Result == "Error",
            _ => _ => true
        };
        PreviewGrid.ItemsSource = _lastDryRun.Rows.Where(predicate).ToList();
    }

    // ==================== ขั้น 3: ตั้งรหัสผ่านเริ่มต้น + นำเข้า ====================

    private void GoToStep3()
    {
        if (_lastDryRun is null) return;

        Step3TitleText.Text = $"รหัสผ่านเริ่มต้นของนักเรียนใหม่ {_lastDryRun.NewCount} คน";
        SumNewText.Text = $"{_lastDryRun.NewCount} คน";
        SumUpdateText.Text = $"{_lastDryRun.DuplicateUpdateCount} คน";
        SumSkipText.Text = $"{_lastDryRun.ErrorCount + _lastDryRun.DuplicateSkipCount} แถว";
        SumNoteText.Text = _lastDryRun.ErrorCount > 0
            ? $"แถวที่มีปัญหา {_lastDryRun.ErrorCount} แถวจะไม่ถูกนำเข้า"
            : string.Empty;
        CommitStatusText.Text = string.Empty;
        SetStep(3);
    }

    private void PasswordMode_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        UpdateStepUi();
    }

    private string? ValidateStep3()
    {
        if (SameForAllRadio.IsChecked == true && string.IsNullOrWhiteSpace(FixedPasswordBox.Text))
        {
            return "กรุณากรอกรหัสผ่านที่ใช้ร่วมกันทั้งชุด";
        }

        if (BirthDateRadio.IsChecked == true && SelectedColumnOrNull(BirthDateColumnCombo) is null)
        {
            return "โหมดวันเกิดต้องจับคู่คอลัมน์วันเกิดในขั้นก่อนหน้า";
        }

        return null;
    }

    /// <summary>ส่งนำเข้าจริง (commit) แล้วเก็บใบรหัสของแถว "ใหม่" ไว้ใน ImportedSlips · null = ล้มเหลว (แจ้งในหน้าแล้ว)</summary>
    private async Task<ImportSummaryDto?> CommitCoreAsync()
    {
        var problem = ValidateStep3();
        if (problem is not null)
        {
            SetCommitError(problem);
            return null;
        }

        ImportOnlyButton.IsEnabled = ImportPrintButton.IsEnabled = BackButton.IsEnabled = false;
        var (success, summary, error) = await _api.ImportCommitAsync(BuildRequest());
        ImportOnlyButton.IsEnabled = ImportPrintButton.IsEnabled = BackButton.IsEnabled = true;

        if (!success || summary is null)
        {
            SetCommitError(error ?? "นำเข้าไม่สำเร็จ");
            return null;
        }

        ImportedSlips.Clear();
        foreach (var row in summary.Rows.Where(r => r.GeneratedPassword is not null))
        {
            ImportedSlips.Add(new PasswordSlipDto
            {
                StudentCode = row.StudentCode,
                FullName = row.FullName,
                ClassName = row.ClassName,
                SchoolEmail = row.Email,
                Password = row.GeneratedPassword!
            });
        }

        ToastService.Success($"นำเข้าสำเร็จ: เพิ่มใหม่ {summary.NewCount} คน, อัปเดต {summary.DuplicateUpdateCount} คน");
        return summary;
    }

    /// <summary>"นำเข้า แล้วพิมพ์ใบรหัส" (โหมดสุ่ม) = commit แล้วเปิดหน้าพิมพ์พร้อมรหัสในหน่วยความจำ (r12) ·
    /// โหมดวันเกิด/รหัสเดียวกัน ไม่มีใบให้พิมพ์ ปุ่มนี้เป็น "นำเข้า" เฉยๆ</summary>
    private async void ImportPrintButton_Click(object sender, RoutedEventArgs e)
    {
        var summary = await CommitCoreAsync();
        if (summary is null) return;

        if (ImportedSlips.Count > 0)
        {
            // รหัสแสดงได้ครั้งเดียว - เปิดหน้าพิมพ์ให้ทันที (ปิดโดยไม่พิมพ์จะถามยืนยันในหน้านั้น)
            var printWindow = new PrintSlipsWindow(ImportedSlips) { Owner = this };
            printWindow.ShowDialog();
        }

        DialogResult = true;
        Close();
    }

    /// <summary>"นำเข้าอย่างเดียว (ไม่พิมพ์)" = ถามยืนยันครั้งเดียวว่ารหัสจะดูไม่ได้อีก แล้วนำเข้า+ปิด</summary>
    private async void ImportOnlyButton_Click(object sender, RoutedEventArgs e)
    {
        var problem = ValidateStep3();
        if (problem is not null)
        {
            SetCommitError(problem);
            return;
        }

        var newCount = _lastDryRun?.NewCount ?? 0;
        if (newCount > 0 && !ConfirmWindow.Ask(this, "นำเข้าโดยไม่พิมพ์ใบรหัส?",
                $"รหัสผ่านที่สุ่มให้นักเรียนใหม่ {newCount} คนจะดูไม่ได้อีกหลังนำเข้า (ระบบเก็บแบบเข้ารหัส)\n" +
                "ภายหลังออกรหัสใหม่ได้ที่ ออกใบรหัสใหม่ › ยังไม่เคยล็อกอิน",
                "นำเข้าโดยไม่พิมพ์"))
        {
            return;
        }

        var summary = await CommitCoreAsync();
        if (summary is null) return;

        ImportedSlips.Clear(); // ไม่พิมพ์ = ไม่เก็บรหัสไว้ใน memory ต่อ
        DialogResult = true;
        Close();
    }

    private void SetCommitError(string message)
    {
        CommitStatusText.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Danger.Default");
        CommitStatusText.Text = message;
    }
}
