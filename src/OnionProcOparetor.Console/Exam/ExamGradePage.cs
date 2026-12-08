using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Microsoft.Win32;
using OnionProcOparetor.Console.Models;
using OnionProcOparetor.Console.Services;

namespace OnionProcOparetor.Console.Exam;

/// <summary>
/// ผลสอบ / ตรวจ (M1-4) ตาม wireframe m1-grade: เลือกรอบ → แท็บ คะแนนรายคน / ตรวจอัตนัย (ทีละข้อ ไล่ทุกคน) /
/// วิเคราะห์รายข้อ + ส่งออก CSV + ประกาศคะแนน (+ คิดคะแนนใหม่หลังแก้เฉลย)
/// Server ไม่มี endpoint วิเคราะห์รายข้อ: หน้านี้ดึงรายละเอียดผู้สอบทุกคนแล้วคำนวณเอง (ห้องละ ~40 คน)
/// </summary>
public sealed partial class ExamGradePage : UserControl
{
    private ApiClient? _api;
    private readonly ComboBox _roundCombo = Ui.Combo(Array.Empty<object>(), width: 360, display: "ListText");
    private readonly TextBlock _summary = Ui.Caption("");
    private readonly Button _exportBtn;
    private readonly Button _exportXlsxBtn;
    private readonly Button _regradeBtn;
    private readonly Button _releaseBtn;
    private readonly ToggleButton _tabScores = new() { Content = "คะแนนรายคน", IsChecked = true, Margin = new Thickness(0, 0, 8, 0) };
    private readonly ToggleButton _tabEssay = new() { Content = "ตรวจอัตนัย", Margin = new Thickness(0, 0, 8, 0) };
    private readonly ToggleButton _tabAnalysis = new() { Content = "วิเคราะห์รายข้อ" };
    private readonly Grid _content = new();
    private readonly TextBlock _heading = Ui.Heading("ผลสอบ / ตรวจ");
    private readonly TextBlock _empty = Ui.Text("", "Caption", 20);

    private readonly DataGrid _scoresGrid;
    private readonly DataGrid _analysisGrid;
    private readonly ComboBox _essayQuestion = Ui.Combo(Array.Empty<object>(), width: 420);
    private readonly DataGrid _essayGrid;
    private readonly TextBlock _essayTitle = Ui.Text("", "Body", bold: true);
    private readonly TextBlock _essayQuestionText = Ui.Text("", "Body");
    private readonly TextBlock _essayWho = Ui.Caption("");
    private readonly TextBlock _essayAnswer = Ui.Text("", "Body");
    private readonly TextBox _points = Ui.Input(width: 70);
    private readonly TextBlock _max = Ui.Text("", null);
    private readonly TextBox _comment = Ui.Input(width: 320, placeholder: "หมายเหตุถึงนักเรียน (ไม่บังคับ)");
    private readonly StackPanel _essayEditor = new();
    private readonly StackPanel _essayView = new();

    private List<ExamRoundDto> _rounds = new();
    private List<ExamAttemptDetailDto> _details = new();
    private bool _suppress;
    private bool _loadedOnce;

    public sealed record ScoreRow(ExamAttemptSummaryDto A)
    {
        public string Who => A.WhoText;
        public string State => A.StateText;
        public string Score => A.ScoreText;
        public string Percent => A.PercentText;
        public string Grading => A.NeedsManualGrading ? "รอตรวจอัตนัย" : "";
    }

    public sealed record EssayRow(ExamAttemptDetailDto D, ExamAttemptItemDto Item)
    {
        public string Who => D.Attempt.WhoText;
        public bool Done => D.Attempt.State != "InProgress";
        public bool Graded => Item.Answer?.ManualPoints is not null;
        public bool Answered => !string.IsNullOrWhiteSpace(Item.Answer?.Text);
        public string Status => !Done ? "กำลังทำ" : Graded ? $"{Item.Answer!.ManualPoints:0.##}/{Item.Question.Points:0.##}" : Answered ? "รอตรวจ" : "ไม่ได้ตอบ";
        public string Total => D.Attempt.ScoreText;
    }

    public sealed record QuestionStat(int No, string Text, string Type, int Answered, string Correct, string Avg, string Distribution);

    public ExamGradePage()
    {
        foreach (var t in new[] { _tabScores, _tabEssay, _tabAnalysis }) t.WithStyle("PillTabButton");
        _exportBtn = Ui.Btn("ส่งออก CSV", async () => await ExportAsync());
        _exportXlsxBtn = Ui.Btn("ส่งออก Excel", async () => await ExportAsync(xlsx: true));
        _regradeBtn = Ui.Btn("คิดคะแนนใหม่", async () => await RegradeAsync());
        _releaseBtn = Ui.Btn("ประกาศคะแนน", async () => await ReleaseAsync(), primary: true);

        _scoresGrid = Ui.Grid(("ผู้สอบ", nameof(ScoreRow.Who), 0), ("สถานะ", nameof(ScoreRow.State), 110), ("คะแนน", nameof(ScoreRow.Score), 100),
            ("%", nameof(ScoreRow.Percent), 70), ("", nameof(ScoreRow.Grading), 130));
        _scoresGrid.MouseDoubleClick += OpenDetailHandler;
        _analysisGrid = Ui.Grid(("ข้อ", nameof(QuestionStat.No), 50), ("โจทย์", nameof(QuestionStat.Text), 0), ("แบบ", nameof(QuestionStat.Type), 100),
            ("ผู้ตอบ", nameof(QuestionStat.Answered), 70), ("ตอบถูก", nameof(QuestionStat.Correct), 90), ("คะแนนเฉลี่ย", nameof(QuestionStat.Avg), 100),
            ("การกระจายคำตอบ", nameof(QuestionStat.Distribution), 260));
        _essayGrid = Ui.Grid(("ผู้ตอบ", nameof(EssayRow.Who), 0), ("ข้อนี้", nameof(EssayRow.Status), 90), ("รวม", nameof(EssayRow.Total), 80));
        _essayGrid.SelectionChanged += (_, _) => { if (!_suppress) ShowEssayAnswer(); };
        _essayQuestion.SelectionChanged += (_, _) => { if (!_suppress) BuildEssayRows(); };

        var top = new DockPanel { Margin = new Thickness(0, 12, 0, 6) };
        var topRight = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var b in new[] { _exportBtn, _exportXlsxBtn, _regradeBtn, _releaseBtn }) { b.Margin = new Thickness(8, 0, 0, 0); topRight.Children.Add(b); }
        var topLeft = new StackPanel { Orientation = Orientation.Horizontal };
        topLeft.Children.Add(_heading);
        _roundCombo.Margin = new Thickness(16, 0, 8, 0);
        topLeft.Children.Add(_roundCombo);
        topLeft.Children.Add(Ui.Btn("รีเฟรช", async () => await LoadRoundAsync()));
        top.Children.Add(topLeft);

        var tabs = new DockPanel { Margin = new Thickness(0, 4, 0, 10) };
        DockPanel.SetDock(topRight, Dock.Right);
        tabs.Children.Add(topRight);
        var tabLeft = new StackPanel { Orientation = Orientation.Horizontal };
        tabLeft.Children.Add(_tabScores);
        tabLeft.Children.Add(_tabEssay);
        tabLeft.Children.Add(_tabAnalysis);
        tabs.Children.Add(tabLeft);
        _tabScores.Click += (_, _) => ShowTab(0);
        _tabEssay.Click += (_, _) => ShowTab(1);
        _tabAnalysis.Click += (_, _) => ShowTab(2);

        BuildEssayLayout();

        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        _summary.Margin = new Thickness(0, 0, 0, 4);
        DockPanel.SetDock(_summary, Dock.Top);
        DockPanel.SetDock(tabs, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(_summary);
        root.Children.Add(tabs);
        var host = new Grid();
        host.Children.Add(_content);
        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        host.Children.Add(_empty);
        root.Children.Add(host);
        Content = root;

        _roundCombo.SelectionChanged += async (_, _) => { if (!_suppress) await LoadRoundAsync(); };
        IsVisibleChanged += async (_, e) => { if (e.NewValue is true) await ReloadRoundsAsync(); };
        ShowTab(0);
    }

    public void Initialize(ApiClient api) => _api = api;

    /// <summary>ผู้คุมสอบ: อ่านอย่างเดียว เห็นเฉพาะคะแนนรายคน (ไม่มีตรวจ/วิเคราะห์/ส่งออก/ประกาศ) ของรอบที่ชุดสอบเปิดให้ (M1-8)</summary>
    private bool ReadOnly => _api?.IsProctor == true;

    private void ApplyReadOnlyMode()
    {
        if (!ReadOnly) return;
        _tabEssay.Visibility = _tabAnalysis.Visibility = Visibility.Collapsed;
        _exportBtn.Visibility = _exportXlsxBtn.Visibility = _regradeBtn.Visibility = _releaseBtn.Visibility = Visibility.Collapsed;
        _scoresGrid.MouseDoubleClick -= OpenDetailHandler;
    }

    private async void OpenDetailHandler(object sender, System.Windows.Input.MouseButtonEventArgs e) => await OpenDetailAsync();

    private ExamRoundDto? Round => _roundCombo.SelectedItem as ExamRoundDto;

    private void BuildEssayLayout()
    {
        _essayView.Children.Add(_essayTitle);
        _essayView.Children.Add(Ui.Caption("ตรวจทีละข้อ ไล่ทุกคน (เร็วกว่าตรวจทีละคน)", 0, 8));
        _essayView.Children.Add(Ui.Caption("โจทย์"));
        _essayView.Children.Add(Ui.Section("", _essayQuestionText));
        _essayView.Children.Add(_essayWho);
        _essayView.Children.Add(Ui.Section("", _essayAnswer));
        _essayView.Children.Add(Ui.Row(Ui.Text("คะแนน", null), _points.Margin(8, 0, 8), _max, _comment.Margin(12)));
        _essayView.Children.Add(Ui.Row(Ui.Btn("‹ คนก่อนหน้า", () => Step(-1)), Ui.Btn("บันทึก + คนถัดไป ›", async () => await SaveEssayAsync(), primary: true, left: 8)));
        _essayEditor.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _essayView });
    }

    private void ShowTab(int i)
    {
        _tabScores.IsChecked = i == 0;
        _tabEssay.IsChecked = i == 1;
        _tabAnalysis.IsChecked = i == 2;
        _content.Children.Clear();
        if (i == 0) _content.Children.Add(_scoresGrid);
        else if (i == 1) BuildEssayPanel();
        else _content.Children.Add(_analysisGrid);
    }

    private OnionProcOparetor.UI.Controls.SplitPane? _essaySplit;

    /// <summary>
    /// แท็บตรวจอัตนัย: ซ้าย = รายชื่อผู้ตอบ · ขวา = คำตอบ + ช่องให้คะแนน (SplitPane ลากปรับขนาดได้)
    /// P2-C1 แก้บั๊ก InvalidOperationException (Pilot 2 ข้อ 3): เดิมสร้าง Grid ใหม่ทุกครั้งที่สลับแท็บแล้วยัด
    /// _essayLeft/_essayEditor ที่ยังเป็นลูกของ Grid ตัวเก่า → "already the child of another Visual" -
    /// ตอนนี้สร้าง SplitPane ครั้งเดียวแล้วใช้ซ้ำ
    /// </summary>
    private void BuildEssayPanel()
    {
        if (_essaySplit is null)
        {
            var left = new DockPanel { Margin = new Thickness(0, 0, 4, 0) };
            var qrow = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            qrow.Children.Add(Ui.Caption("ข้ออัตนัย", 0, 4));
            _essayQuestion.Width = double.NaN;
            _essayQuestion.HorizontalAlignment = HorizontalAlignment.Stretch;
            qrow.Children.Add(_essayQuestion);
            DockPanel.SetDock(qrow, Dock.Top);
            left.Children.Add(qrow);
            left.Children.Add(_essayGrid);
            _essayEditor.Margin = new Thickness(4, 0, 0, 0);
            _essaySplit = new OnionProcOparetor.UI.Controls.SplitPane
            {
                FirstLength = new GridLength(400),
                MinFirst = 280,
                MinSecond = 360,
                First = left,
                Second = _essayEditor,
            };
        }
        _content.Children.Add(_essaySplit);
    }

    // ==================== โหลด ====================

    private async Task ReloadRoundsAsync()
    {
        if (_api is null) return;
        ApplyReadOnlyMode();
        if (ReadOnly) _heading.Text = "ผลสอบ (ดูอย่างเดียว)";
        var keep = Round?.Id;
        var rounds = await _api.GetExamRoundsAsync();
        if (rounds is null)
        {
            _empty.Text = "โหลดรอบสอบไม่สำเร็จ (โมดูลสอบปิดอยู่ หรือเชื่อมต่อ Server ไม่ได้)";
            return;
        }
        _rounds = rounds.Where(r => r.State != "Lobby" && (!ReadOnly || r.ProctorCanSeeResults)).ToList();
        _suppress = true;
        _roundCombo.Items.Clear();
        foreach (var r in _rounds) _roundCombo.Items.Add(r);
        _roundCombo.SelectedItem = _rounds.FirstOrDefault(r => r.Id == keep) ?? _rounds.FirstOrDefault();
        _suppress = false;
        await LoadRoundAsync();
    }

    private async Task LoadRoundAsync()
    {
        if (_api is null) return;
        if (Round is not { } round)
        {
            _details = new();
            _scoresGrid.ItemsSource = null;
            _analysisGrid.ItemsSource = null;
            _summary.Text = "";
            _empty.Text = ReadOnly
                ? "ยังไม่มีรอบสอบที่เจ้าของชุดสอบเปิดให้ผู้คุมสอบดูผล"
                : "ยังไม่มีรอบสอบที่เริ่มแล้ว";
            _empty.Visibility = Visibility.Visible;
            SetButtons(false);
            return;
        }
        _empty.Visibility = Visibility.Collapsed;
        var attempts = await _api.GetExamAttemptsAsync(round.Id) ?? new();
        if (ReadOnly)
        {
            // ผู้คุมสอบดึงรายละเอียดคำตอบไม่ได้ (Server 403) - ใช้สรุปรายคนอย่างเดียว
            _details = new();
            var rows = attempts.OrderBy(a => a.DisplayName).Select(a => new ScoreRow(a)).ToList();
            _scoresGrid.ItemsSource = rows;
            _analysisGrid.ItemsSource = null;
            var finished = attempts.Count(a => a.State != "InProgress");
            _summary.Text = $"ส่งแล้ว {finished}/{attempts.Count} · ดูอย่างเดียว";
            ShowTab(0);
            if (attempts.Count == 0) { _empty.Text = "ยังไม่มีผู้สอบในรอบนี้"; _empty.Visibility = Visibility.Visible; }
            return;
        }
        var details = await Task.WhenAll(attempts.Select(a => _api.GetExamAttemptAsync(a.Id)));
        _details = details.Where(d => d is not null).Select(d => d!).ToList();
        SetButtons(true);
        RefreshAll();
    }

    private void SetButtons(bool on)
    {
        _exportBtn.IsEnabled = _exportXlsxBtn.IsEnabled = on;
        _regradeBtn.IsEnabled = on && Round?.State == "Ended";
        _releaseBtn.IsEnabled = on && Round is { ScoresReleased: false };
        _releaseBtn.Content = Round is { ScoresReleased: true } ? "ประกาศแล้ว" : "ประกาศคะแนน";
    }

    private void RefreshAll()
    {
        var attempts = _details.Select(d => d.Attempt).OrderBy(a => a.DisplayName).ToList();
        _scoresGrid.ItemsSource = attempts.Select(a => new ScoreRow(a)).ToList();

        var essayAnswers = _details.SelectMany(d => d.Items.Where(i => i.Question.Type == "Essay").Select(i => (d, i))).ToList();
        var done = _details.Count(d => d.Attempt.State != "InProgress");
        var waiting = essayAnswers.Count(x => x.d.Attempt.State != "InProgress" && x.i.Answer?.ManualPoints is null && !string.IsNullOrWhiteSpace(x.i.Answer?.Text));
        var essayDone = essayAnswers.Count(x => x.i.Answer?.ManualPoints is not null);
        _summary.Text = $"ส่งแล้ว {done}/{_details.Count}"
            + (essayAnswers.Count > 0 ? $" · ตรวจอัตนัยแล้ว {essayDone}/{essayAnswers.Count}" : "")
            + (Round is { ScoresReleased: true } ? " · ประกาศคะแนนแล้ว" : "");
        _tabEssay.Content = waiting > 0 ? $"ตรวจอัตนัย ({waiting} รอตรวจ)" : "ตรวจอัตนัย";

        // ข้ออัตนัย
        var keepQ = (_essayQuestion.SelectedItem as EssayQ)?.Id;
        var qs = essayAnswers.Select(x => x.i.Question).GroupBy(q => q.Id).Select(g => g.First()).ToList();
        _suppress = true;
        _essayQuestion.Items.Clear();
        foreach (var q in qs)
        {
            var pending = essayAnswers.Count(x => x.i.Question.Id == q.Id && x.d.Attempt.State != "InProgress" && x.i.Answer?.ManualPoints is null && !string.IsNullOrWhiteSpace(x.i.Answer?.Text));
            _essayQuestion.Items.Add(new EssayQ(q.Id, q.Text, q.Points, pending));
        }
        _essayQuestion.SelectedItem = _essayQuestion.Items.OfType<EssayQ>().FirstOrDefault(x => x.Id == keepQ) ?? _essayQuestion.Items.OfType<EssayQ>().FirstOrDefault();
        _suppress = false;
        BuildEssayRows();
        BuildAnalysis();
    }

    private sealed record EssayQ(int Id, string Text, double Points, int Pending)
    {
        public override string ToString() => $"{(Text.Length > 40 ? Text[..40] + "…" : Text)} · {Points:0.##} คะแนน" + (Pending > 0 ? $" ({Pending} รอตรวจ)" : "");
    }

    private void BuildEssayRows()
    {
        var keepAttempt = (_essayGrid.SelectedItem as EssayRow)?.D.Attempt.Id;
        if (_essayQuestion.SelectedItem is not EssayQ q)
        {
            _essayGrid.ItemsSource = null;
            _essayView.Visibility = Visibility.Collapsed;
            return;
        }
        var rows = _details.Select(d => (d, i: d.Items.FirstOrDefault(i => i.Question.Id == q.Id)))
            .Where(x => x.i is not null).Select(x => new EssayRow(x.d, x.i!)).OrderBy(r => r.Who).ToList();
        _suppress = true;
        _essayGrid.ItemsSource = rows;
        var sel = rows.FirstOrDefault(r => r.D.Attempt.Id == keepAttempt)
                  ?? rows.FirstOrDefault(r => r.Done && !r.Graded && r.Answered) ?? rows.FirstOrDefault();
        _essayGrid.SelectedItem = sel;
        _suppress = false;
        ShowEssayAnswer();
    }

    private void ShowEssayAnswer()
    {
        if (_essayGrid.SelectedItem is not EssayRow r || _essayQuestion.SelectedItem is not EssayQ q)
        {
            _essayView.Visibility = Visibility.Collapsed;
            return;
        }
        _essayView.Visibility = Visibility.Visible;
        _essayTitle.Text = $"ข้ออัตนัย · {q.Points:0.##} คะแนน";
        _essayQuestionText.Text = r.Item.Question.Text;
        _essayWho.Text = $"คำตอบของ {r.D.Attempt.WhoText}";
        _essayAnswer.Text = r.Answered ? r.Item.Answer!.Text! : "(ไม่ได้ตอบ)";
        _points.Text = r.Item.Answer?.ManualPoints is { } p ? p.ToString("0.##") : "";
        _max.Text = $"/ {q.Points:0.##}";
        _comment.Text = r.Item.Answer?.TeacherComment ?? "";
        _points.IsEnabled = _comment.IsEnabled = r.Done;
    }

    private void Step(int delta)
    {
        var rows = (_essayGrid.ItemsSource as List<EssayRow>) ?? new();
        var i = rows.IndexOf((EssayRow)_essayGrid.SelectedItem);
        if (i < 0) return;
        var n = Math.Clamp(i + delta, 0, rows.Count - 1);
        _essayGrid.SelectedItem = rows[n];
        _essayGrid.ScrollIntoView(rows[n]);
    }

    private async Task SaveEssayAsync()
    {
        if (_api is null || _essayGrid.SelectedItem is not EssayRow r || _essayQuestion.SelectedItem is not EssayQ q) return;
        if (!r.Done) { ToastService.Info("ผู้สอบยังทำไม่เสร็จ ตรวจไม่ได้"); return; }
        double? pts = null;
        if (!string.IsNullOrWhiteSpace(_points.Text))
        {
            if (!double.TryParse(_points.Text, out var v) || v < 0 || v > q.Points) { ToastService.Error($"คะแนนต้องอยู่ระหว่าง 0-{q.Points:0.##}"); return; }
            pts = v;
        }
        var (ok, msg) = await _api.GradeExamAnswerAsync(r.D.Attempt.Id, q.Id, pts, string.IsNullOrWhiteSpace(_comment.Text) ? null : _comment.Text.Trim());
        if (!Ui.Report(ok, msg)) return;

        // อ่านผู้สอบคนนี้ใหม่ (คะแนนรวมเปลี่ยน) แล้วแทนที่ในรายการ
        var fresh = await _api.GetExamAttemptAsync(r.D.Attempt.Id);
        var rows = (_essayGrid.ItemsSource as List<EssayRow>) ?? new();
        var idx = rows.IndexOf(r);
        if (fresh is not null)
        {
            var di = _details.FindIndex(d => d.Attempt.Id == fresh.Attempt.Id);
            if (di >= 0) _details[di] = fresh;
        }
        RefreshAll();
        var after = (_essayGrid.ItemsSource as List<EssayRow>) ?? new();
        if (after.Count > 0)
        {
            _suppress = true;
            _essayGrid.SelectedItem = after[Math.Clamp(idx + 1, 0, after.Count - 1)];
            _suppress = false;
            ShowEssayAnswer();
        }
    }

    private void BuildAnalysis()
    {
        var stats = new List<QuestionStat>();
        var byQ = _details.Where(d => d.Attempt.State != "InProgress")
            .SelectMany(d => d.Items.Select(i => (d, i))).GroupBy(x => x.i.Question.Id);
        foreach (var g in byQ.OrderBy(g => g.Average(x => x.i.Index)))
        {
            var q = g.First().i.Question;
            var n = g.Count();
            var answered = g.Count(x => x.i.Answer is not null && (x.i.Answer.Selected.Count > 0 || !string.IsNullOrWhiteSpace(x.i.Answer.Text) || x.i.Answer.BoolValue is not null));
            var correct = q.Type == "Essay" ? "-" : $"{g.Count(x => x.i.Answer?.IsCorrect == true) * 100.0 / n:0}%";
            var avg = g.Average(x => x.i.Answer is null ? 0 : (x.i.Answer.ManualPoints ?? x.i.Answer.AutoPoints ?? 0));
            var dist = q.Type switch
            {
                "Choice" => string.Join(" · ", q.Options.Select((o, k) => $"{(char)('ก' + k)}:{g.Count(x => x.i.Answer?.Selected.Contains(o.Id) == true)}{(q.CorrectOptionIds.Contains(o.Id) ? "✓" : "")}")),
                "TrueFalse" => $"ถูก:{g.Count(x => x.i.Answer?.BoolValue == true)} · ผิด:{g.Count(x => x.i.Answer?.BoolValue == false)}",
                _ => ""
            };
            stats.Add(new QuestionStat(stats.Count + 1, q.Text.Length > 80 ? q.Text[..80] + "…" : q.Text, q.TypeLabel, answered, correct, $"{avg:0.##}/{q.Points:0.##}", dist));
        }
        _analysisGrid.ItemsSource = stats;
    }

    // ==================== คำสั่ง ====================

    private async Task OpenDetailAsync()
    {
        if (_scoresGrid.SelectedItem is not ScoreRow r) return;
        var d = _details.FirstOrDefault(x => x.Attempt.Id == r.A.Id);
        if (d is null) return;
        await ExamDialog<bool>.ShowAsync(this, new AttemptDetailDialog(d));
    }

    private async Task ExportAsync(bool xlsx = false)
    {
        if (_api is null || Round is not { } r) return;
        var ext = xlsx ? "xlsx" : "csv";
        var dlg = new SaveFileDialog { FileName = $"exam-round-{r.Id}-results.{ext}", Filter = xlsx ? "Excel|*.xlsx" : "CSV|*.csv" };
        if (dlg.ShowDialog() != true) return;
        var (bytes, error) = xlsx ? await _api.DownloadExamFileAsync($"/api/exam/rounds/{r.Id}/results.xlsx") : await _api.DownloadExamResultsCsvAsync(r.Id);
        if (bytes is null) { ToastService.Error(error ?? "ส่งออกไม่สำเร็จ"); return; }
        try
        {
            await File.WriteAllBytesAsync(dlg.FileName, bytes);
            ToastService.Success(xlsx ? "ส่งออก Excel แล้ว" : "ส่งออก CSV แล้ว");
        }
        catch (Exception ex)
        {
            ToastService.Error($"บันทึกไฟล์ไม่ได้: {ex.Message}");
        }
    }

    private async Task RegradeAsync()
    {
        if (_api is null || Round is not { } r) return;
        if (!Ui.Confirm("คิดคะแนนใหม่ทั้งรอบ จากเฉลยปัจจุบันของโจทย์?\n(ใช้หลังแก้เฉลย · คะแนนที่ครูให้ข้ออัตนัยไม่หาย)", "คิดคะแนนใหม่", this, "คิดคะแนนใหม่")) return;
        var (ok, msg) = await _api.RegradeExamRoundAsync(r.Id);
        if (Ui.Report(ok, msg, "คิดคะแนนใหม่แล้ว")) await LoadRoundAsync();
    }

    private async Task ReleaseAsync()
    {
        if (_api is null || Round is not { } r) return;
        var pending = _details.Count(d => d.Attempt.NeedsManualGrading);
        var warn = pending > 0 ? $"\n\nยังมี {pending} คนที่รอตรวจอัตนัย (นักเรียนจะเห็นคะแนนยังไม่รวมส่วนนั้น)" : "";
        if (!Ui.Confirm($"ประกาศคะแนนรอบ \"{r.Title}\"?\nชุดสอบที่ตั้ง \"เห็นหลังครูประกาศ\" นักเรียนจะเห็นคะแนนทันที{warn}", "ประกาศคะแนน", this, "ประกาศ")) return;
        var (ok, msg) = await _api.ReleaseExamScoresAsync(r.Id);
        if (Ui.Report(ok, msg, "ประกาศคะแนนแล้ว")) await ReloadRoundsAsync();
    }
}
