using System.Windows;
using System.Windows.Controls;
using OnionProcOparetor.Console.Models;
using OnionProcOparetor.Console.Services;

namespace OnionProcOparetor.Console.Exam;

/// <summary>กล่องกรอกข้อความบรรทัดเดียว/หลายบรรทัด (ชื่อคลัง ฯลฯ) · ผล null = ยกเลิก</summary>
internal sealed class InputDialog : ExamDialog<string>
{
    public InputDialog(string title, string label, string initial, string okText = "บันทึก", bool multiline = false)
        : base(title, 460)
    {
        var box = Ui.Input(initial, multiline: multiline);
        Body.Children.Add(Ui.Label(label, 0));
        Body.Children.Add(box);
        Finish(okText, () =>
        {
            if (string.IsNullOrWhiteSpace(box.Text)) { Status.Text = "ต้องกรอกข้อความ"; return; }
            Close(box.Text.Trim());
        });
        Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
    }
}

/// <summary>แชร์ชุดสอบให้ครูคนอื่น · ผล = รายชื่อผู้ใช้ที่แชร์ให้ (ทั้งชุด แทนของเดิม)</summary>
internal sealed class ShareSetDialog : ExamDialog<List<string>>
{
    public ShareSetDialog(ApiClient api, ExamSetSummaryDto set)
        : base("แชร์ชุดสอบให้ครู", 520, $"\"{set.Title}\" · ครูที่ได้รับแชร์เปิด/แก้ชุดนี้และเปิดรอบสอบได้ (ลบชุด/แก้รายชื่อแชร์ = เจ้าของ/Admin เท่านั้น)")
    {
        var box = Ui.Input(Ui.Join(set.SharedWith), multiline: true, height: 90);
        var hint = Ui.Caption("", 4);
        Body.Children.Add(Ui.Label("ชื่อผู้ใช้ของครู (บรรทัดละคน)", 0));
        Body.Children.Add(box);
        Body.Children.Add(hint);
        Finish("บันทึก", () => Close(Ui.Lines(box.Text)));
        Loaded += async (_, _) =>
        {
            try
            {
                var users = await api.GetUsersAsync();
                var names = users.Where(u => u.Role != "Proctor" && !string.Equals(u.Username, set.OwnerUsername, StringComparison.OrdinalIgnoreCase)).Select(u => u.Username).ToList();
                if (names.Count > 0) hint.Text = "ครูในระบบ: " + string.Join(", ", names);
            }
            catch (Exception)
            {
                // Teacher ดูรายชื่อผู้ใช้ไม่ได้ - พิมพ์ชื่อเองได้ Server ตรวจให้
            }
        };
    }
}

/// <summary>ต่อเวลา: ทั้งรอบ หรือเฉพาะเครื่องเดียว · ผล = (นาที, ClientGuid? )</summary>
internal sealed class ExtendDialog : ExamDialog<ExtendDialog.Result>
{
    public sealed record Result(int Minutes, string? ClientGuid);

    public ExtendDialog(string? machineName, string? clientGuid)
        : base("ต่อเวลา", 420, machineName is null ? "ต่อเวลาให้ทั้งรอบสอบ (ทุกเครื่อง)" : $"ต่อเวลาเฉพาะ {machineName}")
    {
        var minutes = Ui.Input("10", width: 80);
        var pills = new WrapPanel();
        foreach (var m in new[] { 5, 10, 15, 30 }) pills.Children.Add(Ui.Btn($"+{m}", () => minutes.Text = m.ToString(), left: 0).Margin(0, 0, 8, 6));
        Body.Children.Add(pills);
        Body.Children.Add(Ui.Row(Ui.Text("ต่อ", null), minutes.Margin(8, 0, 8), Ui.Text("นาที (1-240)", null)));
        Finish("ต่อเวลา", () =>
        {
            if (!int.TryParse(minutes.Text, out var m) || m < 1 || m > 240) { Status.Text = "ต่อเวลาได้ครั้งละ 1-240 นาที"; return; }
            Close(new Result(m, clientGuid));
        });
    }
}

/// <summary>ย้ายผู้สอบไปเครื่องอื่น (เครื่องเดิมพัง) · ผล = ClientGuid ปลายทาง</summary>
internal sealed class MoveClientDialog : ExamDialog<string>
{
    private sealed record Item(string Guid, string Text) { public override string ToString() => Text; }

    public MoveClientDialog(string fromName, IEnumerable<ExamLiveClientDto> candidates, List<ClientMachineDto> allClients, string fromGuid,
        ISet<string>? busyElsewhere = null)
        : base("ย้ายผู้สอบไปเครื่องอื่น", 460, $"จาก {fromName} · ผู้สอบเดิมทำต่อจากข้อที่ค้างไว้บนเครื่องใหม่")
    {
        var inRound = candidates.ToDictionary(c => c.ClientGuid);
        // เฉพาะเครื่องที่ยังไม่มีผู้สอบ (Server ปฏิเสธเครื่องที่มีผู้สอบอยู่แล้ว) · เครื่องที่ถูกเอาออกจากรอบแล้วไม่เสนอ
        // + ไม่เสนอเครื่องที่ติดรอบสอบอื่นที่ยังไม่จบ (M1-8 · ไม่ต้องรอ 409 จาก Server)
        var items = allClients.Where(c => c.ClientGuid != fromGuid
                && !(busyElsewhere?.Contains(c.ClientGuid) ?? false)
                && !(inRound.TryGetValue(c.ClientGuid, out var x) && (x.Attempt is not null || x.Removed)))
            .OrderBy(c => c.MachineName)
            .Select(c => new Item(c.ClientGuid, $"{c.MachineName}{(c.IsOnline ? "" : " (ออฟไลน์)")}"))
            .Cast<object>().ToList();
        var combo = Ui.Combo(items);
        Body.Children.Add(Ui.Label("เครื่องปลายทาง (เฉพาะเครื่องที่ยังไม่มีผู้สอบ)", 0));
        Body.Children.Add(combo);
        Finish("ย้าย", () =>
        {
            if (combo.SelectedItem is Item i) Close(i.Guid);
            else Status.Text = "เลือกเครื่องปลายทาง";
        });
    }
}

/// <summary>เปิดรอบสอบใหม่ (จากชุดสอบ) · สร้างผ่าน API เลยแล้วส่งรอบกลับ</summary>
internal sealed class CreateRoundDialog : ExamDialog<ExamRoundDto>
{
    private sealed record SetItem(ExamSetSummaryDto Set) { public override string ToString() => $"{Set.Title} · {Set.Summary}"; }

    private readonly ApiClient _api;
    private readonly ComboBox _sets;
    private readonly TextBox _title = Ui.Input();
    private readonly TextBox _minutes = Ui.Input(width: 80);
    private readonly RadioButton _all = Ui.Radio("ทุกเครื่อง", "target", true);
    private readonly RadioButton _some = Ui.Radio("เฉพาะเครื่องที่เลือก", "target");
    private readonly WrapPanel _machineBoxes = new() { Margin = new Thickness(18, 0, 0, 0), Visibility = Visibility.Collapsed };
    private readonly CheckBox _dryRun = Ui.Check("รอบทดลอง (บันทึกแทนการปิดโปรแกรม)");
    private readonly List<(CheckBox Box, string Guid)> _boxes = new();

    public CreateRoundDialog(ApiClient api, List<ExamSetSummaryDto> sets, List<ClientMachineDto> clients, int? presetSetId)
        : base("เปิดรอบสอบ", 600, "สร้างรอบแล้วเครื่องจะขึ้นจอรอเริ่มสอบ (ห้องรอ) · กด \"เริ่มสอบ\" เมื่อพร้อม")
    {
        _api = api;
        var items = sets.Select(s => (object)new SetItem(s)).ToList();
        _sets = Ui.Combo(items, items.FirstOrDefault(i => ((SetItem)i).Set.Id == presetSetId));
        _sets.SelectionChanged += (_, _) => ApplySet();

        Body.Children.Add(Ui.Label("ชุดสอบ", 0));
        Body.Children.Add(_sets);
        Body.Children.Add(Ui.Label("ชื่อรอบ (เว้นว่าง = ใช้ชื่อชุดสอบ)"));
        Body.Children.Add(_title);
        Body.Children.Add(Ui.Row(Ui.Text("เวลาสอบ", null), _minutes.Margin(8, 0, 8), Ui.Text("นาที", null)));

        Body.Children.Add(Ui.Label("เครื่องที่สอบ"));
        Body.Children.Add(_all);
        Body.Children.Add(_some);
        foreach (var c in clients.OrderBy(c => c.MachineName))
        {
            var cb = new CheckBox { Content = c.MachineName + (c.IsOnline ? "" : " (ออฟไลน์)"), Width = 150, Margin = new Thickness(0, 0, 4, 4) };
            _boxes.Add((cb, c.ClientGuid));
            _machineBoxes.Children.Add(cb);
        }
        Body.Children.Add(new ScrollViewer { MaxHeight = 180, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _machineBoxes });
        _some.Checked += (_, _) => _machineBoxes.Visibility = Visibility.Visible;
        _all.Checked += (_, _) => _machineBoxes.Visibility = Visibility.Collapsed;

        _dryRun.Margin = new Thickness(0, 12, 0, 0);
        _dryRun.ToolTip = "Agent จะจดว่าจะปิดโปรแกรมอะไรลง log แทนการปิดจริง - ใช้ซ้อมก่อนสอบจริง";
        Body.Children.Add(_dryRun);

        ApplySet();
        Finish("สร้างรอบสอบ", async () => await CreateAsync());
    }

    private void ApplySet()
    {
        if (_sets.SelectedItem is SetItem s)
        {
            _minutes.Text = s.Set.DurationMinutes.ToString();
        }
    }

    private async Task CreateAsync()
    {
        if (_sets.SelectedItem is not SetItem s) { Status.Text = "เลือกชุดสอบก่อน"; return; }
        if (!int.TryParse(_minutes.Text, out var minutes)) { Status.Text = "เวลาสอบต้องเป็นตัวเลข"; return; }
        var all = _all.IsChecked == true;
        var guids = _boxes.Where(b => b.Box.IsChecked == true).Select(b => b.Guid).ToList();
        if (!all && guids.Count == 0) { Status.Text = "เลือกอย่างน้อย 1 เครื่อง (หรือเลือกทุกเครื่อง)"; return; }

        var (ok, msg, data) = await _api.CreateExamRoundAsync(s.Set.Id, string.IsNullOrWhiteSpace(_title.Text) ? null : _title.Text.Trim(),
            all, guids, minutes, _dryRun.IsChecked == true);
        if (!ok || data is null) { Status.Text = msg; return; }
        Close(data.Round);
    }
}

/// <summary>ดูคำตอบทั้งชุดของผู้สอบหนึ่งคน (อ่านอย่างเดียว) จากหน้า ผลสอบ</summary>
internal sealed class AttemptDetailDialog : ExamDialog<bool>
{
    public AttemptDetailDialog(ExamAttemptDetailDto d)
        : base(d.Attempt.WhoText, 720, $"{d.Attempt.StateText} · คะแนน {d.Attempt.ScoreText} ({d.Attempt.PercentText})")
    {
        var panel = new StackPanel();
        foreach (var it in d.Items)
        {
            var q = it.Question;
            var a = it.Answer;
            var pts = a is null ? 0 : (a.ManualPoints ?? a.AutoPoints ?? 0);
            panel.Children.Add(Ui.Text($"ข้อ {it.Index + 1} · {q.TypeLabel} · {pts:0.##}/{q.Points:0.##}", "Body", top: 8, bold: true));
            panel.Children.Add(Ui.Text(q.Text, "Body"));
            panel.Children.Add(Ui.Caption("คำตอบ: " + AnswerText(q, a)));
            if (q.Type != "Essay") panel.Children.Add(Ui.Caption("เฉลย: " + q.AnswerKeyText));
            if (!string.IsNullOrWhiteSpace(a?.TeacherComment)) panel.Children.Add(Ui.Caption("หมายเหตุครู: " + a!.TeacherComment));
        }
        Body.Children.Add(new ScrollViewer { MaxHeight = 460, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = panel });
        Finish(null, null, "ปิด");
    }

    public static string AnswerText(ExamQuestionDto q, ExamAnswerDto? a)
    {
        if (a is null) return "(ไม่ได้ตอบ)";
        return q.Type switch
        {
            "Choice" => a.Selected.Count == 0 ? "(ไม่ได้ตอบ)" : string.Join(", ", q.Options.Where(o => a.Selected.Contains(o.Id)).Select(o => o.Text)),
            "TrueFalse" => a.BoolValue is null ? "(ไม่ได้ตอบ)" : a.BoolValue == true ? "ถูก" : "ผิด",
            _ => string.IsNullOrWhiteSpace(a.Text) ? "(ไม่ได้ตอบ)" : a.Text!
        };
    }
}
