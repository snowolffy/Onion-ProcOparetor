using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using OnionProcOparetor.Console.Models;
using OnionProcOparetor.Console.Services;

namespace OnionProcOparetor.Console.Exam;

/// <summary>แก้/เพิ่มโจทย์ 1 ข้อ (wireframe m1-bank แผงขวา - ใช้ dialog กลางจอแทน) · ผล true = มีการบันทึก/ลบ</summary>
internal sealed class QuestionEditorDialog : ExamDialog<bool>
{
    private readonly ApiClient _api;
    private readonly int _bankId;
    private readonly ExamQuestionDto _q;
    private readonly ComboBox _type;
    private readonly TextBox _text = Ui.Input(multiline: true, height: 90);
    private readonly Border _textPreview = NewPreviewBox();
    private readonly TextBox _category = Ui.Input(width: 160);
    private readonly TextBox _points = Ui.Input("1", width: 70);
    private readonly TextBox _explanation = Ui.Input(multiline: true, height: 56);
    private readonly TextBlock _imageName = Ui.Caption("ไม่มีรูป");
    private readonly Image _imagePreview = new() { MaxHeight = 110, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0), Visibility = Visibility.Collapsed };
    private string? _image;

    private readonly StackPanel _choicePanel = new();
    private readonly StackPanel _optionRows = new();
    private readonly List<OptionRow> _options = new();
    private readonly StackPanel _tfPanel = new();
    private readonly RadioButton _tfTrue = Ui.Radio("ถูก", "tf", true);
    private readonly RadioButton _tfFalse = Ui.Radio("ผิด", "tf");
    private readonly StackPanel _shortPanel = new();
    private readonly TextBox _accepted = Ui.Input(multiline: true, height: 70);

    private sealed class OptionRow
    {
        public int Id;
        public string? Image;
        public CheckBox Correct = null!;
        public TextBox Text = null!;
        public Button ImageButton = null!;
        public FrameworkElement Root = null!;
        public Border Preview = null!;
    }

    // พรีวิวสูตรสด: แสดงเฉพาะเมื่อข้อความมี $ (ไม่มีสูตร = ไม่เปลืองที่)
    private static Border NewPreviewBox()
    {
        var b = new Border { Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 4, 0, 0), CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), Visibility = Visibility.Collapsed };
        b.SetResourceReference(Border.BorderBrushProperty, "Brush.Border.Default");
        b.SetResourceReference(Border.BackgroundProperty, "Brush.Background.Sunken");
        return b;
    }

    private static void UpdatePreview(Border box, string text, double fontSize)
    {
        if (!OnionProcOparetor.MathText.MathSegmenter.ContainsMath(text)) { box.Visibility = Visibility.Collapsed; box.Child = null; return; }
        var m = new OnionProcOparetor.MathText.MathTextBlock { Text = text, FontSize = fontSize, ShowErrors = true };
        m.SetResourceReference(OnionProcOparetor.MathText.MathTextBlock.ForegroundProperty, "Brush.Text.Primary");
        box.Child = m;
        box.Visibility = Visibility.Visible;
    }

    private static readonly string[] TypeLabels =
        { "ปรนัย (ตอบได้ข้อเดียว)", "ปรนัย (ตอบได้หลายข้อ)", "ถูก / ผิด", "เติมคำตอบสั้น", "อัตนัย" };

    public QuestionEditorDialog(ApiClient api, int bankId, ExamQuestionDto? existing, string? defaultCategory)
        : base(existing is null ? "เพิ่มโจทย์" : $"แก้โจทย์ #{existing.Id}", 620)
    {
        _api = api;
        _bankId = bankId;
        _q = existing ?? new ExamQuestionDto { BankId = bankId, Category = defaultCategory };

        _type = Ui.Combo(TypeLabels);
        _type.SelectedIndex = _q.Type switch
        {
            "Choice" => _q.MultiSelect ? 1 : 0,
            "TrueFalse" => 2,
            "ShortAnswer" => 3,
            "Essay" => 4,
            _ => 0
        };
        _type.SelectionChanged += (_, _) => ApplyTypePanels();

        _text.Text = _q.Text;
        _category.Text = _q.Category ?? "";
        _points.Text = _q.Points.ToString("0.##");
        _explanation.Text = _q.Explanation ?? "";
        _image = _q.Image;
        _tfTrue.IsChecked = _q.TrueFalseAnswer != false;
        _tfFalse.IsChecked = _q.TrueFalseAnswer == false;
        _accepted.Text = Ui.Join(_q.AcceptedAnswers);

        Body.Children.Add(Ui.Label("แบบ", 0));
        Body.Children.Add(_type);
        Body.Children.Add(Ui.Label("โจทย์"));
        Body.Children.Add(_text);
        Body.Children.Add(_textPreview);
        Body.Children.Add(Ui.Caption("สูตร: พิมพ์ LaTeX ใน $...$ (แทรกบรรทัด) หรือ $$...$$ (บรรทัดเดี่ยว) · \\$ = เครื่องหมาย $ จริง", 2, 0));
        _text.TextChanged += (_, _) => UpdatePreview(_textPreview, _text.Text, 16);
        UpdatePreview(_textPreview, _text.Text, 16);
        Body.Children.Add(Ui.Row(Ui.Btn("+ แนบรูป", async () => await PickImageAsync(null)), _imageName.Margin(10)));
        Body.Children.Add(_imagePreview);

        _choicePanel.Children.Add(Ui.Label("ตัวเลือก (ติ๊ก = เฉลย)"));
        _choicePanel.Children.Add(_optionRows);
        _choicePanel.Children.Add(Ui.Btn("+ เพิ่มตัวเลือก", () => AddOption(null)));
        Body.Children.Add(_choicePanel);

        _tfPanel.Children.Add(Ui.Label("เฉลย"));
        _tfPanel.Children.Add(Ui.Row(_tfTrue, _tfFalse.Margin(16)));
        Body.Children.Add(_tfPanel);

        _shortPanel.Children.Add(Ui.Label("คำตอบที่ยอมรับ (บรรทัดละหนึ่งคำ · เทียบแบบไม่สนตัวพิมพ์/ช่องว่างส่วนเกิน)"));
        _shortPanel.Children.Add(_accepted);
        Body.Children.Add(_shortPanel);

        Body.Children.Add(Ui.Row(
            new StackPanel { Children = { Ui.Label("หมวด"), _category } },
            new StackPanel { Margin = new Thickness(12, 0, 0, 0), Children = { Ui.Label("คะแนน"), _points } }));
        Body.Children.Add(Ui.Label("คำอธิบายเฉลย (ไม่บังคับ)"));
        Body.Children.Add(_explanation);

        if (_q.Options.Count > 0) foreach (var o in _q.Options) AddOption(o);
        else { AddOption(null); AddOption(null); AddOption(null); AddOption(null); }
        foreach (var r in _options) r.Correct.IsChecked = _q.CorrectOptionIds.Contains(r.Id);

        ApplyTypePanels();
        _ = LoadImagePreviewAsync();

        Finish("บันทึก", async () => await SaveAsync());
        if (existing is not null)
        {
            AddDanger("ลบข้อนี้", async () => await DeleteAsync());
        }
    }

    private bool IsMulti => _type.SelectedIndex == 1;
    private string TypeKey => _type.SelectedIndex switch { 0 or 1 => "Choice", 2 => "TrueFalse", 3 => "ShortAnswer", _ => "Essay" };

    private void ApplyTypePanels()
    {
        _choicePanel.Visibility = TypeKey == "Choice" ? Visibility.Visible : Visibility.Collapsed;
        _tfPanel.Visibility = TypeKey == "TrueFalse" ? Visibility.Visible : Visibility.Collapsed;
        _shortPanel.Visibility = TypeKey == "ShortAnswer" ? Visibility.Visible : Visibility.Collapsed;
        if (!IsMulti)
        {
            // ตัวเลือกเดียว: เหลือเฉลยแค่ข้อแรกที่ติ๊ก
            var first = true;
            foreach (var r in _options)
            {
                if (r.Correct.IsChecked == true) { if (!first) r.Correct.IsChecked = false; first = false; }
            }
        }
    }

    private void AddOption(ExamOptionDto? o)
    {
        var row = new OptionRow { Id = o?.Id ?? (_options.Count == 0 ? 1 : _options.Max(x => x.Id) + 1), Image = o?.Image };
        row.Correct = new CheckBox { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), ToolTip = "เฉลย" };
        row.Correct.Checked += (_, _) =>
        {
            if (IsMulti) return;
            foreach (var other in _options.Where(x => x != row)) other.Correct.IsChecked = false;
        };
        row.Text = Ui.Input(o?.Text ?? "", width: 380);
        row.ImageButton = Ui.Btn(row.Image is null ? "รูป" : "รูป ✓", async () => await PickImageAsync(row), left: 6);
        var remove = Ui.Btn("✕", () =>
        {
            if (_options.Count <= 2) { Status.Text = "ปรนัยต้องมีตัวเลือกอย่างน้อย 2 ข้อ"; return; }
            _options.Remove(row);
            _optionRows.Children.Remove(row.Root);
        }, left: 6);
        row.Preview = NewPreviewBox();
        row.Preview.Margin = new Thickness(26, 2, 0, 4);
        row.Text.TextChanged += (_, _) => UpdatePreview(row.Preview, row.Text.Text, 15);
        UpdatePreview(row.Preview, row.Text.Text, 15);
        row.Root = new StackPanel { Children = { Ui.Row(row.Correct, row.Text, row.ImageButton, remove), row.Preview } };
        _options.Add(row);
        _optionRows.Children.Add(row.Root);
    }

    private async Task PickImageAsync(OptionRow? row)
    {
        var dlg = new OpenFileDialog { Filter = "รูปภาพ|*.png;*.jpg;*.jpeg;*.gif;*.webp", Title = "เลือกรูป (ไม่เกิน 5 MB)" };
        if (dlg.ShowDialog() != true) return;
        var (name, error) = await _api.UploadExamImageAsync(dlg.FileName);
        if (name is null) { Status.Text = error ?? "อัปโหลดรูปไม่สำเร็จ"; return; }
        Status.Text = "";
        if (row is null)
        {
            _image = name;
            await LoadImagePreviewAsync();
        }
        else
        {
            row.Image = name;
            row.ImageButton.Content = "รูป ✓";
        }
    }

    private async Task LoadImagePreviewAsync()
    {
        if (_image is null)
        {
            _imageName.Text = "ไม่มีรูป";
            _imagePreview.Visibility = Visibility.Collapsed;
            return;
        }

        _imageName.Text = _image;
        var bytes = await _api.GetExamAssetAsync(_image);
        if (bytes is null) return;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = new MemoryStream(bytes);
            bmp.EndInit();
            bmp.Freeze();
            _imagePreview.Source = bmp;
            _imagePreview.Visibility = Visibility.Visible;
        }
        catch (Exception)
        {
            // รูปแปลงไม่ได้ (เช่น webp บางรุ่น) - ข้ามพรีวิว ชื่อไฟล์ยังโชว์
        }
    }

    private async Task SaveAsync()
    {
        if (!double.TryParse(_points.Text, out var points)) { Status.Text = "คะแนนต้องเป็นตัวเลข"; return; }
        var q = new ExamQuestionDto
        {
            Id = _q.Id,
            BankId = _bankId,
            Type = TypeKey,
            Text = _text.Text.Trim(),
            Image = _image,
            Points = points,
            Category = string.IsNullOrWhiteSpace(_category.Text) ? null : _category.Text.Trim(),
            Explanation = _explanation.Text
        };
        if (q.Type == "Choice")
        {
            q.MultiSelect = IsMulti;
            // แถวตัวเลือกที่เว้นว่าง (ไม่มีข้อความและไม่มีรูป) ข้ามให้ - ไม่ต้องลบทีละแถวเอง
            var filled = _options.Where(r => !string.IsNullOrWhiteSpace(r.Text.Text) || r.Image is not null).ToList();
            q.Options = filled.Select(r => new ExamOptionDto { Id = r.Id, Text = r.Text.Text, Image = r.Image }).ToList();
            q.CorrectOptionIds = filled.Where(r => r.Correct.IsChecked == true).Select(r => r.Id).ToList();
        }
        else if (q.Type == "TrueFalse") q.TrueFalseAnswer = _tfTrue.IsChecked == true;
        else if (q.Type == "ShortAnswer") q.AcceptedAnswers = Ui.Lines(_accepted.Text.Replace(",", "\n").Length >= 0 ? _accepted.Text : "");

        var (ok, msg, _) = await _api.SaveExamQuestionAsync(_bankId, q);
        if (!ok) { Status.Text = msg; return; }
        Close(true);
    }

    private async Task DeleteAsync()
    {
        if (!Ui.Confirm($"ลบโจทย์ข้อนี้ออกจากคลัง?\n\n{_q.Text}", "ลบโจทย์", this, "ลบ", danger: true)) return;
        var (ok, msg) = await _api.DeleteExamQuestionAsync(_q.Id);
        if (!ok) { Status.Text = msg; return; }
        Close(true);
    }
}

/// <summary>เลือกโจทย์เป็นรายข้อจากคลัง (ชุดสอบ แบบ "เลือกเอง") · ผล = id โจทย์ที่ติ๊ก</summary>
internal sealed class QuestionPickerDialog : ExamDialog<List<int>>
{
    private readonly List<(CheckBox Box, int Id)> _boxes = new();

    public QuestionPickerDialog(List<ExamQuestionDto> questions, IEnumerable<int> selected)
        : base("เลือกโจทย์", 620, $"ติ๊กข้อที่ต้องการ ({questions.Count} ข้อในคลัง)")
    {
        var set = selected.ToHashSet();
        var panel = new StackPanel();
        foreach (var q in questions)
        {
            var cb = new CheckBox
            {
                Content = $"#{q.Id} · {q.TypeLabel} · {(q.Text.Length > 70 ? q.Text[..70] + "…" : q.Text)}",
                IsChecked = set.Contains(q.Id),
                Margin = new Thickness(0, 0, 0, 6)
            };
            _boxes.Add((cb, q.Id));
            panel.Children.Add(cb);
        }
        Body.Children.Add(Ui.Row(Ui.Btn("เลือกทั้งหมด", () => _boxes.ForEach(b => b.Box.IsChecked = true)),
            Ui.Btn("ล้าง", () => _boxes.ForEach(b => b.Box.IsChecked = false), left: 8)));
        Body.Children.Add(new ScrollViewer { MaxHeight = 380, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = panel });
        Finish("ตกลง", () => Close(_boxes.Where(b => b.Box.IsChecked == true).Select(b => b.Id).ToList()));
    }
}
