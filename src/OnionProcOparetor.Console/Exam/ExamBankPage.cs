using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using OnionProcOparetor.Console.Models;
using OnionProcOparetor.Console.Services;

namespace OnionProcOparetor.Console.Exam;

/// <summary>
/// คลังโจทย์ (M1-4) ตาม wireframe m1-bank: เลือกคลัง + ค้นหา + หมวด, ตารางโจทย์, เพิ่ม/แก้ (dialog), นำเข้า/ส่งออก Excel + CSV พร้อมพรีวิว (P2-E5)
/// ต่างจาก wireframe: แก้รายข้อเป็น dialog กลางจอ (ไม่ใช่แผงขวา)
/// </summary>
public sealed partial class ExamBankPage : UserControl
{
    private ApiClient? _api;
    private readonly ComboBox _bankCombo = Ui.Combo(Array.Empty<object>(), width: 260, display: "Display");
    private readonly TextBox _search = Ui.Input(width: 180, placeholder: "ค้นหาโจทย์");
    private readonly ComboBox _category = Ui.Combo(Array.Empty<object>(), width: 150);
    private readonly DataGrid _grid;
    private readonly TextBlock _empty = Ui.Caption("", 12);
    private List<ExamBankDto> _banks = new();
    private List<ExamQuestionDto> _questions = new();
    private bool _loading;

    public sealed record QRow(int No, ExamQuestionDto Q)
    {
        public string Preview => PlainMath(Q.Text.Replace("\r", " ").Replace("\n", " "));
        public string Type => Q.TypeLabel;
        public string Category => Q.Category ?? "";
        public string Points => Q.Points.ToString("0.##");
        public string Key => Q.Type == "Essay" ? "(ตรวจเอง)" : PlainMath(Q.AnswerKeyText);
    }

    /// <summary>
    /// P2-F2: ตารางซ้ายแสดงโจทย์เป็นข้อความธรรมดา - ตัด $ ครอบสูตรออกและแปลง LaTeX ที่พบบ่อยเป็นสัญลักษณ์อ่านออก
    /// (ไม่เรนเดอร์สูตรเต็มเพราะแถวละบรรทัด · แผงขวายังเรนเดอร์ด้วย MathTextBlock เหมือนเดิม)
    /// </summary>
    internal static string PlainMath(string text)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains('$')) return text;
        var s = text;
        // \frac{a}{b} -> a/b · \sqrt{x} -> √x (ซ้อนกันไม่ลึก - พอสำหรับตัวอย่างบรรทัดเดียว)
        for (var i = 0; i < 3; i++)
        {
            s = System.Text.RegularExpressions.Regex.Replace(s, @"\\d?frac\{([^{}]*)\}\{([^{}]*)\}", "($1)/($2)");
            s = System.Text.RegularExpressions.Regex.Replace(s, @"\\sqrt\{([^{}]*)\}", "√($1)");
        }
        s = s.Replace("\\left", "").Replace("\\right", "");
        s = s.Replace("\\times", "×").Replace("\\cdot", "·").Replace("\\div", "÷").Replace("\\pm", "±")
             .Replace("\\leq", "≤").Replace("\\le", "≤").Replace("\\geq", "≥").Replace("\\ge", "≥").Replace("\\neq", "≠")
             .Replace("\\pi", "π").Replace("\\theta", "θ").Replace("\\alpha", "α").Replace("\\beta", "β").Replace("\\infty", "∞")
             .Replace("\\,", " ").Replace("\\;", " ").Replace("\\ ", " ");
        s = s.Replace("^2", "²").Replace("^3", "³").Replace("^{2}", "²").Replace("^{3}", "³");
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\^\{([^{}]*)\}", "^($1)");
        s = s.Replace("$$", "").Replace("$", "");
        return System.Text.RegularExpressions.Regex.Replace(s, @"\s{2,}", " ").Trim();
    }

    public ExamBankPage()
    {
        _grid = Ui.Grid(("#", nameof(QRow.No), 50), ("โจทย์", nameof(QRow.Preview), 0), ("แบบ", nameof(QRow.Type), 120),
            ("หมวด", nameof(QRow.Category), 110), ("เฉลย", nameof(QRow.Key), 170), ("คะแนน", nameof(QRow.Points), 70));
        // E5: คอลัมน์ "โจทย์" กินพื้นที่ที่เหลือ (star) + MinWidth + ตัดท้ายด้วย … ไม่ให้ข้อความล้นไปทับคอลัมน์ "แบบ"
        if (_grid.Columns[1] is DataGridTextColumn qCol)
        {
            qCol.MinWidth = 160;
            var trim = new Style(typeof(TextBlock));
            trim.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
            qCol.ElementStyle = trim;
        }
        _grid.MouseDoubleClick += async (_, _) => await EditSelectedAsync();

        var toolbar = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        void Add(UIElement el) { if (el is FrameworkElement fe) fe.Margin = new Thickness(0, 0, 8, 6); toolbar.Children.Add(el); }
        Add(_bankCombo);
        Add(Ui.Btn("+ คลังใหม่", async () => await NewBankAsync()));
        Add(Ui.Btn("เปลี่ยนชื่อ", async () => await RenameBankAsync()));
        Add(Ui.Btn("ลบคลัง", async () => await DeleteBankAsync(), danger: true));
        Add(_search);
        Add(_category);
        Add(Ui.Btn("ดาวน์โหลดไฟล์ตัวอย่าง (.xlsx)", async () => await SaveSampleAsync()));
        Add(Ui.Btn("นำเข้า Excel / CSV…", async () => await ImportAsync()));
        Add(Ui.Btn("ส่งออก Excel", async () => await ExportAsync()));
        Add(Ui.Btn("+ เพิ่มโจทย์", async () => await EditAsync(null), primary: true));

        _bankCombo.SelectionChanged += async (_, _) => { if (!_loading) await LoadQuestionsAsync(); };
        _search.TextChanged += (_, _) => ApplyFilter();
        _category.SelectionChanged += (_, _) => ApplyFilter();

        var root = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.Children.Add(Ui.Heading("คลังโจทย์"));
        Grid.SetRow(toolbar, 1);
        toolbar.Margin = new Thickness(0, 10, 0, 6);
        root.Children.Add(toolbar);
        var listHost = new Grid();
        listHost.Children.Add(_grid);
        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.VerticalAlignment = VerticalAlignment.Center;
        listHost.Children.Add(_empty);

        // P2-C1: SplitPane (ลากปรับขนาดได้) ซ้าย = ตารางโจทย์ · ขวา = รายละเอียดข้อที่เลือก (ตาม p2-splitpane)
        _grid.SelectionChanged += (_, _) => ShowDetail();
        var detailCard = new Border { Padding = new Thickness(14), Margin = new Thickness(0) }.WithStyle("CardFill");
        detailCard.VerticalAlignment = VerticalAlignment.Stretch;
        detailCard.Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _detail };
        var body = new OnionProcOparetor.UI.Controls.SplitPane
        {
            FirstLength = new GridLength(1.5, GridUnitType.Star),
            MinFirst = 360,
            MinSecond = 280,
            First = listHost,
            Second = detailCard,
        };
        ShowDetail();
        Grid.SetRow(body, 2);
        root.Children.Add(body);
        Content = root;

        IsVisibleChanged += async (_, e) => { if (e.NewValue is true) await LoadBanksAsync(); };
    }

    public void Initialize(ApiClient api) => _api = api;

    private readonly StackPanel _detail = new();

    /// <summary>แผงขวา: รายละเอียดโจทย์ข้อที่เลือก (อ่านอย่างเดียว · กด "แก้โจทย์" เปิด dialog แก้)</summary>
    private void ShowDetail()
    {
        _detail.Children.Clear();
        if (_grid.SelectedItem is not QRow r)
        {
            _detail.Children.Add(Ui.Caption("เลือกโจทย์จากตารางทางซ้ายเพื่อดูรายละเอียด · ดับเบิลคลิกเพื่อแก้"));
            return;
        }

        var q = r.Q;
        _detail.Children.Add(Ui.Heading($"โจทย์ข้อ {r.No}"));
        var pills = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 10) };
        pills.Children.Add(Ui.Pill(q.TypeLabel));
        if (!string.IsNullOrWhiteSpace(q.Category)) pills.Children.Add(Ui.Pill(q.Category!));
        pills.Children.Add(Ui.Pill($"{q.Points:0.##} คะแนน"));
        _detail.Children.Add(pills);
        _detail.Children.Add(Ui.MathText(q.Text, bottom: 8, fontSize: 15));
        if (!string.IsNullOrEmpty(q.Image)) _detail.Children.Add(Ui.Caption("มีรูปแนบ", 0, 8));

        if (q.Type == "Choice")
        {
            foreach (var o in q.Options)
            {
                var correct = q.CorrectOptionIds.Contains(o.Id);
                _detail.Children.Add(Ui.MathText((correct ? "✓ " : "○ ") + o.Text, bottom: 2, bold: correct, fontSize: 15));
            }
        }
        else if (q.Type != "Essay")
        {
            _detail.Children.Add(Ui.Label("เฉลย", 4));
            _detail.Children.Add(Ui.Text(q.AnswerKeyText, "Body"));
        }
        else
        {
            _detail.Children.Add(Ui.Caption("อัตนัย · ครูตรวจเอง"));
        }

        if (!string.IsNullOrWhiteSpace(q.Explanation))
        {
            _detail.Children.Add(Ui.Label("คำอธิบายเฉลย", 10));
            _detail.Children.Add(Ui.Text(q.Explanation!, "Caption"));
        }

        _detail.Children.Add(Ui.Btn("แก้โจทย์", async () => await EditAsync(q), primary: true).Margin(0, 14));
    }

    private int? BankId => (_bankCombo.SelectedItem as ExamBankDto)?.Id;

    private async Task LoadBanksAsync(int? selectId = null)
    {
        if (_api is null) return;
        var keep = selectId ?? BankId;
        var banks = await _api.GetExamBanksAsync();
        if (banks is null) { _empty.Text = "โหลดคลังโจทย์ไม่สำเร็จ (โมดูลสอบปิดอยู่ หรือเชื่อมต่อ Server ไม่ได้)"; return; }
        _banks = banks;
        _loading = true;
        _bankCombo.Items.Clear();
        foreach (var b in banks) _bankCombo.Items.Add(b);
        _bankCombo.SelectedItem = banks.FirstOrDefault(b => b.Id == keep) ?? banks.FirstOrDefault();
        _loading = false;
        await LoadQuestionsAsync();
    }

    private async Task LoadQuestionsAsync()
    {
        if (_api is null) return;
        if (BankId is not { } id)
        {
            _questions = new();
            ApplyFilter();
            _empty.Text = "ยังไม่มีคลังโจทย์ · กด \"+ คลังใหม่\" เพื่อสร้างคลังแรก";
            return;
        }
        _questions = await _api.GetExamQuestionsAsync(id) ?? new();
        var cats = _questions.Select(q => q.Category).Where(c => !string.IsNullOrWhiteSpace(c)).Distinct().OrderBy(c => c).Cast<object>().ToList();
        var keep = _category.SelectedItem as string;
        _category.Items.Clear();
        _category.Items.Add("ทุกหมวด");
        foreach (var c in cats) _category.Items.Add(c);
        _category.SelectedItem = keep is not null && cats.Contains(keep) ? keep : "ทุกหมวด";
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var cat = _category.SelectedItem as string;
        var term = _search.Text.Trim();
        var rows = _questions
            .Where(q => cat is null or "ทุกหมวด" || q.Category == cat)
            .Where(q => term.Length == 0 || q.Text.Contains(term, StringComparison.OrdinalIgnoreCase))
            .Select((q, i) => new QRow(i + 1, q)).ToList();
        _grid.ItemsSource = rows;
        _empty.Text = rows.Count == 0 && BankId is not null ? (_questions.Count == 0 ? "คลังนี้ยังไม่มีโจทย์ · เพิ่มทีละข้อหรือนำเข้าจาก Excel/CSV" : "ไม่พบโจทย์ตามตัวกรอง") : _empty.Text;
        _empty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task NewBankAsync()
    {
        if (_api is null) return;
        var name = await ExamDialog<string>.ShowAsync(this, new InputDialog("คลังโจทย์ใหม่", "ชื่อคลัง", "", "สร้าง"));
        if (name is null) return;
        var (ok, msg, bank) = await _api.SaveExamBankAsync(null, name, null);
        if (Ui.Report(ok, msg, "สร้างคลังแล้ว")) await LoadBanksAsync(bank?.Id);
    }

    private async Task RenameBankAsync()
    {
        if (_api is null || _bankCombo.SelectedItem is not ExamBankDto b) return;
        var name = await ExamDialog<string>.ShowAsync(this, new InputDialog("เปลี่ยนชื่อคลัง", "ชื่อคลัง", b.Name));
        if (name is null) return;
        var (ok, msg, _) = await _api.SaveExamBankAsync(b.Id, name, b.Description);
        if (Ui.Report(ok, msg, "เปลี่ยนชื่อแล้ว")) await LoadBanksAsync(b.Id);
    }

    private async Task DeleteBankAsync()
    {
        if (_api is null || _bankCombo.SelectedItem is not ExamBankDto b) return;
        if (!Ui.Confirm($"ลบคลัง \"{b.Name}\" พร้อมโจทย์ทั้ง {b.QuestionCount} ข้อ?\n(คลังที่ถูกใช้ในชุดสอบลบไม่ได้)", "ลบคลังโจทย์", this, "ลบคลัง", danger: true)) return;
        var (ok, msg) = await _api.DeleteExamBankAsync(b.Id);
        if (Ui.Report(ok, msg, "ลบคลังแล้ว")) await LoadBanksAsync();
    }

    private async Task EditSelectedAsync()
    {
        if (_grid.SelectedItem is QRow r) await EditAsync(r.Q);
    }

    private async Task EditAsync(ExamQuestionDto? q)
    {
        if (_api is null || BankId is not { } id) { ToastService.Info("สร้างหรือเลือกคลังโจทย์ก่อน"); return; }
        var cat = _category.SelectedItem as string;
        var changed = await ExamDialog<bool>.ShowAsync(this, new QuestionEditorDialog(_api, id, q, cat is null or "ทุกหมวด" ? null : cat));
        if (changed)
        {
            await LoadBanksAsync(id);
        }
    }

    private async Task ImportAsync()
    {
        if (_api is null || _bankCombo.SelectedItem is not ExamBankDto b) { ToastService.Info("สร้างหรือเลือกคลังโจทย์ก่อน"); return; }
        var n = await ExamDialog<int>.ShowAsync(this, new ImportQuestionsDialog(_api, b.Id, b.Name));
        if (n > 0)
        {
            ToastService.Success($"นำเข้า {n} ข้อแล้ว");
            await LoadBanksAsync(b.Id);
        }
    }

    /// <summary>ไฟล์ตัวอย่าง .xlsx จาก Server (ชีต "โจทย์" + ชีต "คำอธิบาย")</summary>
    private async Task SaveSampleAsync()
    {
        if (_api is null) return;
        var dlg = new SaveFileDialog { FileName = "exam-questions-sample.xlsx", Filter = "Excel|*.xlsx" };
        if (dlg.ShowDialog() != true) return;
        await SaveFromServerAsync("/api/exam/import-sample.xlsx", dlg.FileName, "บันทึกไฟล์ตัวอย่างแล้ว");
    }

    /// <summary>ส่งออกโจทย์ทั้งคลังเป็น .xlsx (รูปแบบเดียวกับไฟล์ตัวอย่าง นำเข้ากลับได้)</summary>
    private async Task ExportAsync()
    {
        if (_api is null || _bankCombo.SelectedItem is not ExamBankDto b) { ToastService.Info("สร้างหรือเลือกคลังโจทย์ก่อน"); return; }
        var dlg = new SaveFileDialog { FileName = $"exam-bank-{b.Name}.xlsx", Filter = "Excel|*.xlsx" };
        if (dlg.ShowDialog() != true) return;
        await SaveFromServerAsync($"/api/exam/banks/{b.Id}/export.xlsx", dlg.FileName, "ส่งออก Excel แล้ว");
    }

    private async Task SaveFromServerAsync(string url, string path, string successText)
    {
        var (bytes, error) = await _api!.DownloadExamFileAsync(url);
        if (bytes is null) { ToastService.Error(error ?? "ดาวน์โหลดไม่สำเร็จ"); return; }
        try
        {
            await File.WriteAllBytesAsync(path, bytes);
            ToastService.Success(successText);
        }
        catch (Exception ex)
        {
            ToastService.Error($"บันทึกไม่ได้: {ex.Message}");
        }
    }
}
