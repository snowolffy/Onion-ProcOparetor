using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using OnionProcOparetor.Console.Models;
using OnionProcOparetor.Console.Services;

namespace OnionProcOparetor.Console.Exam;

/// <summary>
/// คุมสอบ (M1-4) ตาม wireframe m1-proctor: หัวรอบ (ชื่อ/สถานะ/นับถอยหลัง/ต่อเวลา/จบรอบ) + ตัวเลขสรุป + ผังเครื่อง
/// (สถานะ/ผู้สอบ/ความคืบหน้ารายเครื่อง) + แถบเหตุการณ์ · ก่อนเริ่ม = "รอเริ่ม" + ปุ่มใหญ่ "เริ่มสอบ (พร้อม N/M)"
/// อัปเดตสดจาก LabHub ExamLiveChanged / ExamRoundChanged (+ poll สำรองทุก 10 วินาที ถ้า hub หลุด)
/// ต่างจาก wireframe: เมนูเครื่องเป็นเมนูคลิก (ไม่ใช่แผงขวา - ไม่มีปุ่มดูจอ) · เรียงเครื่องตามแถว/คอลัมน์ผังที่นั่งแล้วชื่อ
/// ไม่มีปุ่มส่งข้อความ และไม่มีตัวเลข "ยกมือ" · ผู้คุม (Proctor) เปิดรอบไม่ได้ (Server ให้เฉพาะ Admin/Teacher)
/// </summary>
public sealed class ExamProctorPage : UserControl
{
    private ApiClient? _api;
    private LabHubClient? _hub;
    private Func<List<ClientMachineDto>> _getClients = () => new();

    private readonly ComboBox _roundCombo = Ui.Combo(Array.Empty<object>(), width: 340, display: "ListText");
    private readonly Button _newRound;
    private readonly TextBlock _empty = Ui.Text("", "Caption", 24);
    private readonly TextBlock _title = Ui.Text("", "Heading2");
    private readonly Border _stateBadge = new() { CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _stateText = new() { FontSize = 12, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _subtitle = Ui.Caption("");
    private readonly TextBlock _countdown = new() { FontSize = 26, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
    private readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly WrapPanel _stats = new() { Margin = new Thickness(0, 12, 0, 8) };
    private readonly WrapPanel _seats = new();
    private readonly StackPanel _events = new();
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(10) };
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(400) };

    private List<ExamRoundDto> _rounds = new();
    private ExamLiveDto? _live;
    private DateTime _liveFetchedLocal;
    private bool _loading;
    private bool _suppressCombo;
    private int? _wantRoundId;
    private bool _pendingReload;

    public ExamProctorPage()
    {
        _newRound = Ui.Btn("+ เปิดรอบสอบ…", async () => await NewRoundAsync(), primary: true);
        _stateBadge.Child = _stateText;
        _countdown.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text.Primary");

        var top = new DockPanel { Margin = new Thickness(0, 12, 0, 10) };
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(Ui.Heading("คุมสอบ"));
        _roundCombo.Margin = new Thickness(16, 0, 8, 0);
        left.Children.Add(_roundCombo);
        left.Children.Add(Ui.Btn("รีเฟรช", async () => await ReloadAsync()));
        DockPanel.SetDock(_newRound, Dock.Right);
        top.Children.Add(_newRound);
        top.Children.Add(left);

        // หัวรอบ
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
        titleRow.Children.Add(_title);
        titleRow.Children.Add(_stateBadge);
        var headLeft = new StackPanel { Children = { titleRow, _subtitle } };
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
        var headRight = new StackPanel { Orientation = Orientation.Horizontal };
        headRight.Children.Add(_countdown);
        headRight.Children.Add(_actions);
        DockPanel.SetDock(headRight, Dock.Right);
        head.Children.Add(headRight);
        head.Children.Add(headLeft);
        var headCard = new Border { Padding = new Thickness(14), Child = head }.WithStyle("Card");

        // เนื้อหา: ผังเครื่อง | เหตุการณ์
        var seatScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _seats };
        var evScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _events };
        var evCard = new Border { Padding = new Thickness(12), Margin = new Thickness(12, 0, 0, 0), Width = 300 }.WithStyle("Card");
        var evStack = new DockPanel();
        var evTitle = Ui.Text("เหตุการณ์", "Body", bottom: 6, bold: true);
        DockPanel.SetDock(evTitle, Dock.Top);
        evStack.Children.Add(evTitle);
        evStack.Children.Add(evScroll);
        evCard.Child = evStack;

        var mid = new Grid();
        mid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        mid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var seatCol = new DockPanel();
        var seatHint = Ui.Caption("ผังเครื่อง · กดเครื่องเพื่อ ต่อเวลาเฉพาะเครื่อง / ย้ายผู้สอบไปเครื่องอื่น / เอาออกจากรอบ", 0, 6);
        DockPanel.SetDock(seatHint, Dock.Top);
        seatCol.Children.Add(seatHint);
        seatCol.Children.Add(seatScroll);
        mid.Children.Add(seatCol);
        Grid.SetColumn(evCard, 1);
        mid.Children.Add(evCard);

        var body = new DockPanel();
        DockPanel.SetDock(headCard, Dock.Top);
        DockPanel.SetDock(_stats, Dock.Top);
        body.Children.Add(headCard);
        body.Children.Add(_stats);
        body.Children.Add(mid);

        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        var host = new Grid();
        host.Children.Add(body);
        host.Children.Add(_empty);
        root.Children.Add(host);
        body.Visibility = Visibility.Collapsed;
        _bodyHolder = body;
        Content = root;

        _roundCombo.SelectionChanged += async (_, _) =>
        {
            if (_suppressCombo) return;
            await LoadLiveAsync();
        };

        _tick.Tick += (_, _) => UpdateCountdown();
        _poll.Tick += async (_, _) => await ReloadAsync(keepSelection: true);
        _debounce.Tick += async (_, _) =>
        {
            _debounce.Stop();
            if (_pendingReload) { _pendingReload = false; await ReloadAsync(); }
            else await LoadLiveAsync();
        };
        IsVisibleChanged += async (_, e) =>
        {
            if (e.NewValue is true) { _tick.Start(); _poll.Start(); await ReloadAsync(); }
            else { _tick.Stop(); _poll.Stop(); }
        };
    }

    private readonly DockPanel _bodyHolder;

    public void Initialize(ApiClient api, LabHubClient hub, Func<List<ClientMachineDto>> getClients)
    {
        _api = api;
        _hub = hub;
        _getClients = getClients;
        _newRound.Visibility = api.IsProctor ? Visibility.Collapsed : Visibility.Visible;
        hub.ExamLiveChanged += OnHub;
        hub.ExamRoundChanged += OnHub;
    }

    private void OnHub(ExamHubEvent e) => Dispatcher.BeginInvoke(() =>
    {
        if (!IsVisible) return;
        if (_selected?.Id == e.RoundId)
        {
            // รวมเหตุการณ์ที่ถี่ (ตอบข้อ/เหตุการณ์ต่อเนื่อง) เป็นการดึงครั้งเดียว
            _debounce.Stop();
            _debounce.Start();
        }
        else
        {
            _pendingReload = true;
            _debounce.Stop();
            _debounce.Start();
        }
    });

    /// <summary>ให้ไปเลือกรอบนี้ (เช่นเพิ่งเปิดจากหน้าชุดสอบ)</summary>
    public async Task ShowRoundAsync(int roundId)
    {
        _wantRoundId = roundId;
        await ReloadAsync();
    }

    private ExamRoundDto? _selected => _roundCombo.SelectedItem as ExamRoundDto;

    // ==================== โหลดข้อมูล ====================

    public async Task ReloadAsync(bool keepSelection = true)
    {
        if (_api is null || _loading) return;
        _loading = true;
        try
        {
            var rounds = await _api.GetExamRoundsAsync();
            if (rounds is null)
            {
                _empty.Text = "โหลดรอบสอบไม่สำเร็จ (โมดูลสอบปิดอยู่ หรือเชื่อมต่อ Server ไม่ได้)";
                _empty.Visibility = Visibility.Visible;
                _bodyHolder.Visibility = Visibility.Collapsed;
                return;
            }

            // ยังไม่จบมาก่อน แล้วรอบที่จบล่าสุด (Server เรียงใหม่สุดก่อน)
            _rounds = rounds.Where(r => r.State != "Ended").OrderByDescending(r => r.Id)
                .Concat(rounds.Where(r => r.State == "Ended").Take(15)).ToList();
            var keepId = _wantRoundId ?? (keepSelection ? _selected?.Id : null);
            _wantRoundId = null;
            _suppressCombo = true;
            _roundCombo.Items.Clear();
            foreach (var r in _rounds) _roundCombo.Items.Add(r);
            _roundCombo.SelectedItem = _rounds.FirstOrDefault(r => r.Id == keepId) ?? _rounds.FirstOrDefault();
            _suppressCombo = false;
        }
        finally
        {
            _loading = false;
        }
        await LoadLiveAsync();
    }

    private async Task LoadLiveAsync()
    {
        if (_api is null) return;
        if (_selected is not { } round)
        {
            _live = null;
            _bodyHolder.Visibility = Visibility.Collapsed;
            _empty.Text = _api.IsProctor ? "ยังไม่มีรอบสอบที่ต้องคุม" : "ยังไม่มีรอบสอบ · สร้างชุดสอบแล้วกด \"เปิดรอบสอบ\"";
            _empty.Visibility = Visibility.Visible;
            return;
        }

        var live = await _api.GetExamLiveAsync(round.Id);
        var events = await _api.GetExamEventsAsync(round.Id, 80);
        if (live is null) return;
        _live = live;
        _liveFetchedLocal = DateTime.UtcNow;
        _empty.Visibility = Visibility.Collapsed;
        _bodyHolder.Visibility = Visibility.Visible;

        // ข้อมูลหัวรอบอัปเดตตามที่ Server ตอบล่าสุด (เช่นต่อเวลาแล้ว EndsAt เปลี่ยน)
        var idx = _rounds.FindIndex(r => r.Id == live.Round.Id);
        if (idx >= 0) _rounds[idx] = live.Round;
        Render(live, events ?? new());
    }

    // ==================== วาด ====================

    private static bool NeedsAttention(ExamLiveClientDto c) =>
        c.Attempt is { State: "InProgress" } && c.LastEvent is { Type: "ForbiddenProcess" or "ForbiddenWeb" or "Rebooted" or "ShellClosed" or "FocusLost" }
        && (DateTime.UtcNow - c.LastEvent.At).TotalMinutes < 10;

    private void Render(ExamLiveDto live, List<ExamEventDto> events)
    {
        var r = live.Round;
        _title.Text = r.Title;
        _stateText.Text = r.StateLabel;
        var (bg, fg) = r.State switch
        {
            "Running" => ("Brush.Badge.Online.Background", "Brush.Status.Online"),
            "Lobby" => ("Brush.Badge.Warning.Background", "Brush.Status.WarningText"),
            _ => ("Brush.Background.Sunken", "Brush.Text.Secondary")
        };
        _stateBadge.SetResourceReference(Border.BackgroundProperty, bg);
        _stateText.SetResourceReference(TextBlock.ForegroundProperty, fg);
        var proctors = r.ProctorUsernames.Count > 0 ? " · ผู้คุม: " + string.Join(", ", r.ProctorUsernames) : "";
        _subtitle.Text = r.State switch
        {
            "Lobby" => $"เวลาสอบ {r.DurationMinutes} นาที · ชุด \"{r.SetTitle}\"{proctors}",
            _ => $"เริ่ม {r.StartedAt?.ToLocalTime():HH:mm} · จบ {(r.EndedAt ?? r.EndsAt)?.ToLocalTime():HH:mm}{proctors}"
        };

        // ปุ่มหัวรอบ
        _actions.Children.Clear();
        var ready = live.Summary.Identified;
        var total = live.Summary.Machines;
        if (r.State == "Lobby")
        {
            // ผู้คุมสอบลบรอบไม่ได้ (Server ให้เฉพาะ Admin/Teacher)
            if (_api is { IsProctor: false }) _actions.Children.Add(Ui.Btn("ลบรอบ", async () => await DeleteRoundAsync(r), left: 0).Margin(0, 0, 8));
            _actions.Children.Add(Ui.Btn($"เริ่มสอบ (พร้อม {ready}/{total})", async () => await StartAsync(r, ready, total), primary: true));
        }
        else if (r.State == "Running")
        {
            _actions.Children.Add(Ui.Btn("ต่อเวลา…", async () => await ExtendAsync(null, null)).Margin(0, 0, 8));
            _actions.Children.Add(Ui.Btn("จบรอบสอบ…", async () => await EndAsync(r), danger: true));
        }
        UpdateCountdown();

        // ตัวเลขสรุป
        var cs = live.Clients;
        int Count(Func<ExamLiveClientDto, bool> f) => cs.Count(f);
        _stats.Children.Clear();
        AddStat("ยังไม่ระบุตัว", Count(c => !c.Removed && c.Attempt is null && c.Online), null);
        AddStat("กำลังทำ", live.Summary.InProgress, null);
        AddStat("ส่งแล้ว", live.Summary.Submitted, "Brush.Status.Online");
        AddStat("ต้องดู", Count(NeedsAttention), "Brush.Status.WarningText");
        AddStat("หลุด", Count(c => !c.Removed && !c.Online && r.State != "Ended"), "Brush.Danger.Default");

        // ผังเครื่อง
        _seats.Children.Clear();
        foreach (var c in cs.OrderBy(c => c.SeatRow ?? int.MaxValue).ThenBy(c => c.SeatCol ?? int.MaxValue).ThenBy(c => c.MachineName))
            _seats.Children.Add(BuildSeat(c, r));
        if (cs.Count == 0) _seats.Children.Add(Ui.Caption("ยังไม่มีเครื่องในรอบนี้"));

        // เหตุการณ์
        _events.Children.Clear();
        foreach (var e in events)
        {
            var line = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var time = Ui.Caption(e.At.ToLocalTime().ToString("HH:mm"));
            time.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(time, Dock.Left);
            line.Children.Add(time);
            line.Children.Add(Ui.Text(EventText(e), "Body"));
            _events.Children.Add(line);
        }
        if (events.Count == 0) _events.Children.Add(Ui.Caption("ยังไม่มีเหตุการณ์"));
    }

    private void AddStat(string label, int value, string? brush)
    {
        var num = new TextBlock { Text = value.ToString(), FontSize = 20, FontWeight = FontWeights.Bold };
        num.SetResourceReference(TextBlock.ForegroundProperty, brush ?? "Brush.Text.Primary");
        var card = new Border { Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 8, 6), MinWidth = 96, Child = new StackPanel { Children = { Ui.Caption(label), num } } }
            .WithStyle("Card");
        _stats.Children.Add(card);
    }

    private static string EventText(ExamEventDto e)
    {
        var who = string.IsNullOrWhiteSpace(e.MachineName) ? "" : e.MachineName + " ";
        var label = e.Type switch
        {
            "RoundStarted" => "เริ่มสอบ",
            "RoundEnded" => "จบรอบ",
            "TimeUp" => "หมดเวลา",
            "Identified" => "ระบุตัวแล้ว",
            "Resumed" => "กลับมาทำต่อ",
            "Submitted" => "ส่งข้อสอบ",
            "TimedOut" => "หมดเวลา (ระบบส่งให้)",
            "ClientLost" => "หลุดการเชื่อมต่อ",
            "ClientBack" => "กลับมาเชื่อมต่อ",
            "Rebooted" => "รีบูต",
            "ForbiddenProcess" => "พยายามเปิดโปรแกรมต้องห้าม",
            "ForbiddenWeb" => "พยายามเปิดเว็บต้องห้าม",
            "Extended" => "ต่อเวลา",
            "Moved" => "ย้ายเครื่อง",
            "ClientRemoved" => "เอาออกจากรอบ",
            "ScoresReleased" => "ประกาศคะแนน",
            "ShellClosed" => "ปิดโปรแกรมสอบ",
            "ShellRestarted" => "เปิดโปรแกรมสอบใหม่",
            "FocusLost" => "ออกจากหน้าสอบ",
            _ => e.Type
        };
        // Identified/Submitted/Resumed: Server เขียนรายละเอียดครบอยู่แล้ว ("ระบุตัวแล้ว · ชื่อ ...") ไม่ต่อป้ายซ้ำ
        if (e.Type is "Identified" or "Submitted" or "Resumed" && !string.IsNullOrWhiteSpace(e.Detail)) return $"{who}{e.Detail}".Trim();
        return $"{who}{label}{(string.IsNullOrWhiteSpace(e.Detail) ? "" : " · " + e.Detail)}".Trim();
    }

    private UIElement BuildSeat(ExamLiveClientDto c, ExamRoundDto round)
    {
        string who, status, bg = "Brush.Background.Card", border = "Brush.Border.Default";
        var dashed = false;
        if (c.Removed) { who = "—"; status = "เอาออกจากรอบแล้ว"; bg = "Brush.Background.Sunken"; dashed = true; }
        else if (round.State != "Ended" && !c.Online) { who = c.Attempt?.DisplayName ?? "—"; status = "หลุด"; bg = "Brush.Background.Sunken"; dashed = true; }
        else if (c.Attempt is null) { who = "ยังไม่ระบุตัว"; status = round.State == "Lobby" ? "รอ" : "ยังไม่เข้าสอบ"; bg = "Brush.Background.Sunken"; }
        else
        {
            var a = c.Attempt;
            who = string.IsNullOrWhiteSpace(a.DisplayName) ? (a.IdentityKind == "Anonymous" ? "(ไม่ระบุตัว)" : "ผู้สอบ") : a.DisplayName!;
            if (a.State != "InProgress")
            {
                status = a.State switch { "TimedOut" => "หมดเวลา · ส่งแล้ว", "ForceSubmitted" => "ถูกส่งโดยครู", _ => "ส่งแล้ว" };
                bg = "Brush.Badge.Online.Background"; border = "Brush.Status.Online";
            }
            else
            {
                status = $"ข้อ {Math.Min(a.CurrentIndex + 1, Math.Max(a.Total, 1))}/{a.Total} · ตอบ {a.Answered}";
                if (NeedsAttention(c))
                {
                    status = c.LastEvent!.Type switch { "ForbiddenProcess" => "เปิดโปรแกรมต้องห้าม", "ForbiddenWeb" => "เปิดเว็บต้องห้าม", "Rebooted" => "รีบูต", _ => "ต้องดู" };
                    bg = "Brush.Badge.Warning.Background"; border = "Brush.Status.Warning";
                }
            }
        }
        if (c.ExtraMinutes > 0) status += $" · +{c.ExtraMinutes} น.";

        var stack = new StackPanel();
        stack.Children.Add(Ui.Text(c.MachineName, "Body", bold: true));
        var w = Ui.Caption(who); w.TextTrimming = TextTrimming.CharacterEllipsis; w.TextWrapping = TextWrapping.NoWrap;
        var s = Ui.Caption(status); s.TextTrimming = TextTrimming.CharacterEllipsis; s.TextWrapping = TextWrapping.NoWrap;
        stack.Children.Add(w);
        stack.Children.Add(s);
        var tile = new Border { Width = 150, Height = 68, Margin = new Thickness(0, 0, 8, 8), Padding = new Thickness(8, 6, 8, 6), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1.5), Child = stack, Cursor = System.Windows.Input.Cursors.Hand };
        tile.SetResourceReference(Border.BackgroundProperty, bg);
        tile.SetResourceReference(Border.BorderBrushProperty, border);
        tile.ToolTip = $"{c.MachineName}\n{who}\n{status}" + (c.LastEvent is null ? "" : $"\nล่าสุด: {c.LastEvent.Type} {c.LastEvent.Detail}");
        if (dashed) tile.Opacity = 0.75;
        tile.MouseLeftButtonUp += (_, _) => OpenSeatMenu(tile, c, round);
        return tile;
    }

    private void OpenSeatMenu(FrameworkElement tile, ExamLiveClientDto c, ExamRoundDto round)
    {
        var menu = new ContextMenu { PlacementTarget = tile, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        MenuItem Item(string text, Func<Task> act, bool enabled = true)
        {
            var mi = new MenuItem { Header = text, IsEnabled = enabled };
            mi.Click += async (_, _) => await act();
            return menu.Items.Add(mi) >= 0 ? mi : mi;
        }
        var running = round.State == "Running";
        Item("ต่อเวลาเฉพาะเครื่องนี้…", () => ExtendAsync(c.MachineName, c.ClientGuid), running && !c.Removed);
        Item("ย้ายผู้สอบไปเครื่องอื่น…", () => MoveAsync(c), round.State != "Ended" && !c.Removed);
        Item("เอาเครื่องออกจากรอบ…", () => RemoveAsync(c, round), round.State != "Ended" && !c.Removed);
        menu.IsOpen = true;
    }

    private void UpdateCountdown()
    {
        if (_live is null) return;
        var r = _live.Round;
        if (r.State == "Running" && r.EndsAt is { } end)
        {
            var serverNow = _live.ServerNowUtc + (DateTime.UtcNow - _liveFetchedLocal);
            var left = end - serverNow;
            _countdown.Text = left <= TimeSpan.Zero ? "หมดเวลา" : Ui.Countdown(left);
        }
        else
        {
            _countdown.Text = r.State == "Lobby" ? "รอเริ่ม" : "จบแล้ว";
        }
    }

    // ==================== คำสั่ง ====================

    private async Task NewRoundAsync()
    {
        if (_api is null) return;
        var sets = await _api.GetExamSetsAsync();
        if (sets is null || sets.Count == 0) { ToastService.Info("ยังไม่มีชุดสอบ · สร้างชุดสอบที่หน้า ชุดสอบ ก่อน"); return; }
        var clients = _getClients();
        if (clients.Count == 0) clients = await _api.GetClientsAsync();
        var round = await ExamDialog<ExamRoundDto>.ShowAsync(this, new CreateRoundDialog(_api, sets, clients, null));
        if (round is null) return;
        ToastService.Success($"เปิดรอบสอบ \"{round.Title}\" แล้ว (รอเริ่ม)");
        await ShowRoundAsync(round.Id);
    }

    private async Task StartAsync(ExamRoundDto r, int ready, int total)
    {
        if (_api is null) return;
        if (ready < total && !Ui.Confirm($"ยังระบุตัวไม่ครบ ({ready}/{total} เครื่อง) · เริ่มสอบเลย?\nเครื่องที่ยังไม่ระบุตัวเข้าสอบทีหลังได้ แต่เวลาจบพร้อมกัน", "เริ่มสอบ", this, "เริ่มสอบ")) return;
        var (ok, msg) = await _api.StartExamRoundAsync(r.Id);
        if (Ui.Report(ok, msg, "เริ่มสอบแล้ว")) await LoadLiveAsync();
    }

    private async Task ExtendAsync(string? machine, string? guid)
    {
        if (_api is null || _selected is not { } r) return;
        var res = await ExamDialog<ExtendDialog.Result>.ShowAsync(this, new ExtendDialog(machine, guid));
        if (res is null) return;
        var (ok, msg) = await _api.ExtendExamRoundAsync(r.Id, res.Minutes, res.ClientGuid);
        if (Ui.Report(ok, msg, $"ต่อเวลา {res.Minutes} นาทีแล้ว")) await LoadLiveAsync();
    }

    private async Task MoveAsync(ExamLiveClientDto c)
    {
        if (_api is null || _selected is not { } r || _live is null) return;
        var clients = _getClients();
        if (clients.Count == 0) clients = await _api.GetClientsAsync();
        var busy = (await _api.GetExamBusyClientsAsync(r.Id))?.Select(b => b.ClientGuid).ToHashSet();
        var to = await ExamDialog<string>.ShowAsync(this, new MoveClientDialog(c.MachineName, _live.Clients, clients, c.ClientGuid, busy));
        if (to is null) return;
        var (ok, msg) = await _api.MoveExamClientAsync(r.Id, c.ClientGuid, to);
        if (Ui.Report(ok, msg, "ย้ายผู้สอบแล้ว")) await LoadLiveAsync();
    }

    private async Task RemoveAsync(ExamLiveClientDto c, ExamRoundDto r)
    {
        if (_api is null) return;
        var who = c.Attempt?.DisplayName is { Length: > 0 } n ? $" ({n})" : "";
        if (!Ui.Confirm($"เอา {c.MachineName}{who} ออกจากรอบสอบ?\nผู้สอบบนเครื่องนี้จะถูกส่งข้อสอบให้ตามที่ทำไว้ และเครื่องกลับเป็นกฎปกติ", "เอาเครื่องออกจากรอบ", this, "เอาออก")) return;
        var (ok, msg) = await _api.RemoveExamClientAsync(r.Id, c.ClientGuid);
        if (Ui.Report(ok, msg, "เอาเครื่องออกแล้ว")) await LoadLiveAsync();
    }

    private async Task EndAsync(ExamRoundDto r)
    {
        if (_api is null) return;
        if (!Ui.Confirm($"จบรอบสอบ \"{r.Title}\" ตอนนี้?\nผู้สอบที่ยังทำอยู่จะถูกส่งข้อสอบให้ และทุกเครื่องกลับเป็นกฎปกติ", "จบรอบสอบ", this, "จบรอบสอบ", danger: true)) return;
        var (ok, msg) = await _api.EndExamRoundAsync(r.Id);
        if (Ui.Report(ok, msg, "จบรอบสอบแล้ว")) await ReloadAsync();
    }

    private async Task DeleteRoundAsync(ExamRoundDto r)
    {
        if (_api is null) return;
        if (!Ui.Confirm($"ลบรอบสอบ \"{r.Title}\" (ยังไม่เริ่ม)?", "ลบรอบสอบ", this, "ลบรอบ", danger: true)) return;
        var (ok, msg) = await _api.DeleteExamRoundAsync(r.Id);
        if (Ui.Report(ok, msg, "ลบรอบแล้ว")) await ReloadAsync(keepSelection: false);
    }
}
