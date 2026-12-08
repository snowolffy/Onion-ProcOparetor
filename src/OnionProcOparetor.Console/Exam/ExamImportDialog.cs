using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Microsoft.Win32;
using OnionProcOparetor.Console.Models;
using OnionProcOparetor.Console.Services;

namespace OnionProcOparetor.Console.Exam;

/// <summary>
/// นำเข้าโจทย์จาก Excel (.xlsx) หรือ CSV (P2-E5, ตาม wireframe p2-excel-import) ·
/// ขั้น 1 เลือกไฟล์ → ขั้น 2 ตรวจก่อนนำเข้า (พรีวิวทุกแถว แถวที่ผิดแดง + เหตุผลไทย ข้ามไป ไม่ทำให้ทั้งไฟล์ล้ม) → ขั้น 3 เสร็จ ·
/// ผล = จำนวนข้อที่นำเข้า (0 = ไม่ได้นำเข้า) · ไฟล์ .xlsx ส่งไปให้ Server อ่าน (ไม่ต้องมี library ฝั่ง Console)
/// </summary>
internal sealed partial class ImportQuestionsDialog : ExamDialog<int>
{
    private readonly ApiClient _api;
    private readonly int _bankId;

    private byte[]? _xlsx;
    private string? _csv;
    private string _fileName = "";
    private string? _sheet;
    private ExamImportReportDto? _report;
    private int _imported;
    private bool _done;

    private readonly Border[] _stepDots = new Border[3];
    private readonly TextBlock[] _stepLabels = new TextBlock[3];

    private readonly StackPanel _pickPanel = new();
    private readonly StackPanel _reviewPanel = new();
    private readonly StackPanel _donePanel = new();

    private readonly TextBlock _fileLabel = Ui.Text("", bold: true);
    private readonly TextBlock _sheetLabel = Ui.Caption("ชีต");
    private readonly ComboBox _sheetCombo = new() { MinWidth = 140, MinHeight = 26, Padding = new Thickness(8, 2, 8, 2) };
    private readonly Border _okBadge = Ui.Pill("", "Brush.Background.Sunken");
    private readonly Border _badBadge = Ui.Pill("", "Brush.Badge.Danger.Background", "Brush.Danger.Default");
    private readonly DataGrid _grid;
    private readonly CheckBox _useCategory = Ui.Check("ใส่หมวดให้ข้อที่ยังไม่มีหมวด:", false, 0);
    private readonly TextBox _category = Ui.Input(width: 220);
    private readonly TextBlock _doneText = Ui.Text("", "Heading2");
    private readonly Button _importButton;
    private bool _loadingSheets;

    public ImportQuestionsDialog(ApiClient api, int bankId, string bankName)
        : base("นำเข้าโจทย์จากไฟล์", 820, $"เข้าคลัง \"{bankName}\" · รองรับ .xlsx และ .csv · แถวแรกเป็นหัวคอลัมน์ตามไฟล์ตัวอย่าง")
    {
        _api = api;
        _bankId = bankId;

        // ---- ตัวบอกขั้น ----
        var steps = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        string[] names = { "เลือกไฟล์", "ตรวจก่อนนำเข้า", "เสร็จ" };
        for (var i = 0; i < 3; i++)
        {
            var dot = new Border
            {
                Width = 20, Height = 20, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1.5),
                Child = new TextBlock { Text = (i + 1).ToString(), FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
            var label = new TextBlock { Text = names[i], FontSize = 12, Margin = new Thickness(8, 0, 22, 0), VerticalAlignment = VerticalAlignment.Center };
            _stepDots[i] = dot;
            _stepLabels[i] = label;
            steps.Children.Add(dot);
            steps.Children.Add(label);
        }
        Body.Children.Add(steps);

        // ---- ขั้น 1 ----
        _pickPanel.Children.Add(Ui.Text("เลือกไฟล์ Excel (.xlsx) หรือ CSV ที่กรอกตามไฟล์ตัวอย่าง · ถ้ายังไม่มี กด \"ดาวน์โหลดไฟล์ตัวอย่าง\" ด้านล่าง (มีชีต \"คำอธิบาย\" บอกวิธีกรอกทุกคอลัมน์)", "Body", bottom: 12));
        _pickPanel.Children.Add(Ui.Btn("เลือกไฟล์…", async () => await PickAsync(), primary: true));
        Body.Children.Add(_pickPanel);

        // ---- ขั้น 2 ----
        _sheetCombo.SelectionChanged += async (_, _) =>
        {
            if (_loadingSheets || _sheetCombo.SelectedItem is not string s || s == _sheet) return;
            _sheet = s;
            await PreviewAsync();
        };
        var fileBar = new StackPanel { Orientation = Orientation.Horizontal };
        fileBar.Children.Add(_fileLabel.Margin(0, 0, 10));
        fileBar.Children.Add(_sheetLabel.Margin(0, 0, 6));
        fileBar.Children.Add(_sheetCombo);
        _sheetLabel.VerticalAlignment = VerticalAlignment.Center;
        _fileLabel.VerticalAlignment = VerticalAlignment.Center;
        var other = Ui.Btn("เลือกไฟล์อื่น", async () => await PickAsync());
        other.Padding = new Thickness(12, 4, 12, 4);
        var bar = new DockPanel { LastChildFill = false };
        DockPanel.SetDock(other, Dock.Right);
        bar.Children.Add(other);
        bar.Children.Add(fileBar);
        var barBox = new Border { Padding = new Thickness(12, 8, 12, 8), CornerRadius = new CornerRadius(6), Child = bar, Margin = new Thickness(0, 0, 0, 10) };
        barBox.SetResourceReference(Border.BackgroundProperty, "Brush.Background.Sunken");
        _reviewPanel.Children.Add(barBox);

        var badges = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        badges.Children.Add(_okBadge);
        badges.Children.Add(_badBadge);
        _reviewPanel.Children.Add(badges);

        _grid = BuildGrid();
        var gridBox = new Border { Height = 260, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Child = _grid, Margin = new Thickness(0, 0, 0, 10) };
        gridBox.SetResourceReference(Border.BorderBrushProperty, "Brush.Border.Default");
        _reviewPanel.Children.Add(gridBox);

        _category.Margin = new Thickness(8, 0, 0, 0);
        _category.IsEnabled = false;
        _useCategory.Click += (_, _) => { _category.IsEnabled = _useCategory.IsChecked == true; if (_category.IsEnabled) _category.Focus(); };
        _reviewPanel.Children.Add(Ui.Row(_useCategory, _category));
        _reviewPanel.Visibility = Visibility.Collapsed;
        Body.Children.Add(_reviewPanel);

        // ---- ขั้น 3 ----
        _donePanel.Children.Add(_doneText);
        _donePanel.Children.Add(Ui.Caption("โจทย์ที่นำเข้าอยู่ท้ายคลังแล้ว · แถวที่มีปัญหาไม่ได้นำเข้า แก้ในไฟล์แล้วนำเข้าอีกครั้งได้", 6));
        _donePanel.Visibility = Visibility.Collapsed;
        Body.Children.Add(_donePanel);

        Finish("นำเข้า", async () => await PrimaryAsync());
        _importButton = PrimaryButton!;
        _importButton.IsEnabled = false;

        // ปุ่มไฟล์ตัวอย่างชิดซ้ายของแถบปุ่ม (role Leading ของ DialogShell)
        var sample = Ui.Btn("ดาวน์โหลดไฟล์ตัวอย่าง (.xlsx)", async () => await SaveSampleAsync());
        OnionProcOparetor.UI.Controls.DialogShell.SetRole(sample, OnionProcOparetor.UI.Controls.DialogButtonRole.Leading);
        Shell.Buttons.Add(sample);

        SetStep(1);
    }

    private static DataGrid BuildGrid()
    {
        var g = Ui.Grid();
        void Col(string header, string path, double width)
        {
            var trim = new Style(typeof(TextBlock));
            trim.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
            g.Columns.Add(new DataGridTextColumn
            {
                Header = header,
                Binding = new Binding(path),
                Width = new DataGridLength(width),
                ElementStyle = trim,
            });
        }
        Col("แถว", nameof(ExamImportPreviewRowDto.Row), 48);
        Col("ปัญหา", nameof(ExamImportPreviewRowDto.IssueText), 280);
        Col("ประเภท", nameof(ExamImportPreviewRowDto.Type), 100);
        Col("โจทย์", nameof(ExamImportPreviewRowDto.TextOneLine), 230);
        Col("ก", nameof(ExamImportPreviewRowDto.OptA), 84);
        Col("ข", nameof(ExamImportPreviewRowDto.OptB), 84);
        Col("ค", nameof(ExamImportPreviewRowDto.OptC), 84);
        Col("ง", nameof(ExamImportPreviewRowDto.OptD), 84);
        Col("เฉลย", nameof(ExamImportPreviewRowDto.Answer), 90);
        Col("คะแนน", nameof(ExamImportPreviewRowDto.Points), 64);

        // แถวที่มีปัญหา = พื้นแดงอ่อน (ตาม wireframe) ต่อจากสไตล์แถวเดิมของตาราง
        var baseStyle = (Style)Application.Current.FindResource("ConsoleGridRowStyle");
        var rowStyle = new Style(typeof(DataGridRow), baseStyle);
        var bad = new DataTrigger { Binding = new Binding(nameof(ExamImportPreviewRowDto.HasIssue)), Value = true };
        bad.Setters.Add(new Setter(DataGridRow.BackgroundProperty, new DynamicResourceExtension("Brush.Badge.Danger.Background")));
        rowStyle.Triggers.Add(bad);
        g.RowStyle = rowStyle;
        return g;
    }

    private void SetStep(int step)
    {
        for (var i = 0; i < 3; i++)
        {
            var on = i + 1 == step;
            _stepDots[i].SetResourceReference(Border.BackgroundProperty, on ? "Brush.Text.Primary" : "Brush.Background.Card");
            _stepDots[i].SetResourceReference(Border.BorderBrushProperty, on ? "Brush.Text.Primary" : "Brush.Border.Default");
            ((TextBlock)_stepDots[i].Child).SetResourceReference(TextBlock.ForegroundProperty, on ? "Brush.Background.Card" : "Brush.Text.Secondary");
            _stepLabels[i].SetResourceReference(TextBlock.ForegroundProperty, on ? "Brush.Text.Primary" : "Brush.Text.Secondary");
            _stepLabels[i].FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
        }
        _pickPanel.Visibility = step == 1 ? Visibility.Visible : Visibility.Collapsed;
        _reviewPanel.Visibility = step == 2 ? Visibility.Visible : Visibility.Collapsed;
        _donePanel.Visibility = step == 3 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task PickAsync()
    {
        var dlg = new OpenFileDialog
        {
            Filter = "Excel / CSV|*.xlsx;*.csv;*.txt|Excel (*.xlsx)|*.xlsx|CSV (*.csv)|*.csv|ทุกไฟล์|*.*",
            Title = "เลือกไฟล์โจทย์"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var ext = Path.GetExtension(dlg.FileName).ToLowerInvariant();
            if (ext == ".xls") { Status.Text = "ไฟล์ .xls (Excel เก่า) ไม่รองรับ · เปิดใน Excel แล้ว Save As เป็น .xlsx"; return; }
            _xlsx = null; _csv = null;
            if (ext == ".xlsx") _xlsx = await File.ReadAllBytesAsync(dlg.FileName);
            else _csv = await File.ReadAllTextAsync(dlg.FileName);
        }
        catch (Exception ex) { Status.Text = $"อ่านไฟล์ไม่ได้: {ex.Message}"; return; }
        _fileName = Path.GetFileName(dlg.FileName);
        _sheet = null;
        Status.Text = "";
        if (!_useCategory.IsChecked.GetValueOrDefault() && _category.Text.Length == 0) _category.Text = Path.GetFileNameWithoutExtension(_fileName);
        await PreviewAsync();
    }

    private string? CategoryOrNull => _useCategory.IsChecked == true && _category.Text.Trim().Length > 0 ? _category.Text.Trim() : null;

    private async Task PreviewAsync()
    {
        _importButton.IsEnabled = false;
        Status.Text = "กำลังตรวจไฟล์…";
        var result = await _api.ImportExamFileAsync(_bankId, _xlsx, _csv, _sheet, dryRun: true, defaultCategory: null);
        var rep = result.Report;
        if (rep is null)
        {
            Status.Text = result.Message ?? "ตรวจไฟล์ไม่สำเร็จ";
            return;
        }
        Status.Text = "";
        ApplyReport(rep);
    }

    /// <summary>แสดงผลตรวจ (พรีวิว) ในขั้น 2 · แยกจาก PreviewAsync เพื่อให้ harness ถ่ายภาพป้อนข้อมูลตัวอย่างได้โดยไม่ต่อ Server</summary>
    private void ApplyReport(ExamImportReportDto rep)
    {
        _report = rep;
        _fileLabel.Text = _fileName;

        _loadingSheets = true;
        _sheetCombo.Items.Clear();
        foreach (var s in rep.Sheets) _sheetCombo.Items.Add(s);
        _sheet = rep.Sheet;
        _sheetCombo.SelectedItem = rep.Sheet;
        _loadingSheets = false;
        var isXlsx = _xlsx is not null;
        _sheetLabel.Visibility = _sheetCombo.Visibility = isXlsx ? Visibility.Visible : Visibility.Collapsed;

        var invalid = rep.TotalRows - rep.ValidRows;
        ((TextBlock)_okBadge.Child).Text = $"นำเข้าได้ {rep.ValidRows} ข้อ";
        ((TextBlock)_badBadge.Child).Text = $"มีปัญหา {invalid} แถว (ข้าม)";
        _badBadge.Visibility = invalid > 0 ? Visibility.Visible : Visibility.Collapsed;
        _grid.ItemsSource = rep.Rows;

        _importButton.Content = $"นำเข้า {rep.ValidRows} ข้อ";
        _importButton.IsEnabled = rep.ValidRows > 0;
        if (rep.ValidRows == 0) Status.Text = rep.Errors.FirstOrDefault()?.Message is { } m ? $"ไม่มีแถวที่นำเข้าได้ · {m}" : "ไม่มีแถวที่นำเข้าได้";
        SetStep(2);
    }

    private async Task PrimaryAsync()
    {
        if (_done) { Close(_imported); return; }
        if (_report is null) return;
        _importButton.IsEnabled = false;
        var r = await _api.ImportExamFileAsync(_bankId, _xlsx, _csv, _sheet, dryRun: false, defaultCategory: CategoryOrNull);
        if (r.Imported <= 0)
        {
            Status.Text = r.Message ?? "นำเข้าไม่สำเร็จ";
            _importButton.IsEnabled = true;
            return;
        }
        _imported = r.Imported;
        _done = true;
        _doneText.Text = $"นำเข้าแล้ว {r.Imported} ข้อ";
        _importButton.Content = "ปิด";
        _importButton.IsEnabled = true;
        SetStep(3);
    }

    private async Task SaveSampleAsync()
    {
        var dlg = new SaveFileDialog { FileName = "exam-questions-sample.xlsx", Filter = "Excel|*.xlsx" };
        if (dlg.ShowDialog() != true) return;
        var (bytes, error) = await _api.DownloadExamFileAsync("/api/exam/import-sample.xlsx");
        if (bytes is null) { Status.Text = error ?? "ดาวน์โหลดไม่สำเร็จ"; return; }
        try
        {
            await File.WriteAllBytesAsync(dlg.FileName, bytes);
            ToastService.Success("บันทึกไฟล์ตัวอย่างแล้ว");
        }
        catch (Exception ex) { Status.Text = $"บันทึกไม่ได้: {ex.Message}"; }
    }
}
