using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OnionProcOparetor.ExamShell.Services;
using OnionProcOparetor.UI.Controls;
using OnionProcOparetor.UI.Services;

namespace OnionProcOparetor.ExamShell;

/// <summary>
/// ตัวคุมทั้งโปรแกรม (state machine): Boot -> Lobby(ระบุตัว/รอเริ่ม) -> Question -> End
///
/// สัญญากับ AgentTray (M1-2): เปิดแบบไม่มี arg เมื่อมีสอบ · single-instance · เต็มจอ topmost · ปิดไม่ได้
/// (Alt+F4 ถูกกัน) · ปิดตัวเองเมื่อ GET /api/exam/agent/current คืน exam = null (2 ครั้งติด)
/// ทุกการเรียก Server เป็น async (UI ไม่ค้าง) · คำตอบส่งผ่านคิวเบื้องหลัง (AnswerSync)
/// </summary>
public partial class ShellWindow : Window
{
    private enum Phase { Boot, Lobby, Question, End }

    private static readonly string[] HandReasonTexts = { "ขอถามครู", "โปรแกรมค้าง", "เครื่องมีปัญหา", "อื่นๆ" };

    private readonly ShellOptions _o;
    private readonly HttpClient _agentHttp = new() { Timeout = TimeSpan.FromSeconds(20) };
    private ShellBootstrap.Identity? _id;
    private ExamApi? _api;
    private ExamInfo? _exam;
    private IdentifyResponse? _ident;
    private AnswerSync? _sync;
    private Phase _phase = Phase.Boot;

    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    private bool _polling;
    private bool _identifying;
    private bool _startingQuestions;
    private int _nullStreak;
    private DateTime _nextIdentifyRetry = DateTime.MinValue;
    private DateTime _lastResultFetch = DateTime.MinValue;
    private DateTime _lastFocusReport = DateTime.MinValue;
    private DateTime? _endsAtUtc;
    private bool _timeUpHandled;
    // P2-E7: ตัวเลขนับถอยหลังเปลี่ยนตรงขอบวินาทีของเวลา Server (ตั้งเวลาปลุกครั้งถัดไปให้ตรงขอบ ไม่ใช่เดินทุก 250 ms)
    private readonly DispatcherTimer _cd = new(DispatcherPriority.Send);
    private int _lastCdSecs = -1;
    private bool _allowClose;
    private bool _submitting;
    private bool _endIsTimeUp;
    private string? _lastLoginId, _lastLoginPw, _pendingToken;
    private int _handReason = -1;
    private DateTime? _lastSaved;
    private int _pending;
    private bool _offline;
    private int _roundIdSeen = -1;
    private DateTime? _logoStamp;
    private bool _logoShown;
    private string _clockText = "";

    public ShellWindow(ShellOptions options)
    {
        _o = options;
        InitializeComponent();
        BuildHandReasons();
        WindowFade.Attach(this, fadeOutOnClose: false);   // fade เข้าตอนเปิด (จอสอบไม่ fade ออก: ปิดผ่าน Shutdown)
        Conn.DetailsOpening += (_, _) => FillConnectionDetails();
        Root.SizeChanged += (_, _) => ApplyShellScale();

        Lobby.GuestSubmitted += OnGuestSubmitted;
        Lobby.RaiseHandRequested += OpenHand;
        Lobby.LoginForm.LoginRequested += (id, pw) => _ = HandleLoginAsync(id, pw, force: false);
        Lobby.LoginForm.ForceLoginRequested += () => _ = HandleLoginAsync(_lastLoginId ?? "", _lastLoginPw ?? "", force: true);
        Lobby.LoginForm.SavePasswordRequested += (a, b) => _ = HandleChangePasswordAsync(a, b);

        Question.ImageLoader = LoadImageAsync;
        Question.AnswerChanged += q => _sync?.EnqueueAnswer(q);
        Question.Navigated += idx => _sync?.EnqueuePosition(idx);
        Question.SubmitRequested += OpenConfirm;
        Question.RaiseHandRequested += OpenHand;

        _poll.Tick += async (_, _) => await PollOnceAsync();
        _tick.Tick += (_, _) => OnTick();
        _cd.Tick += (_, _) => { _cd.Stop(); UpdateCountdown(); };
        Question.CountdownChanged += text => { if (!string.IsNullOrEmpty(_o.Script)) LogFlip(text); };
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); Toast.Visibility = Visibility.Collapsed; };

        Loaded += async (_, _) => await OnLoadedAsync();
        Closing += OnClosing;
        Deactivated += OnDeactivated;
    }

    // ================================================================= เริ่มต้น / หน้าต่าง

    private async Task OnLoadedAsync()
    {
        if (!_o.Windowed)
        {
            // เต็มจอจอหลัก + อยู่บนสุด (จอที่สองเป็นหน้าที่ของจอล็อกของ AgentTray)
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = 0; Top = 0;
            Width = SystemParameters.PrimaryScreenWidth;
            Height = SystemParameters.PrimaryScreenHeight;
            Topmost = true;
            Activate();
        }
        else
        {
            ResizeMode = ResizeMode.CanMinimize;
            ShowInTaskbar = true;
#if DEBUG
            if (_o.Size is { } sz) _shotSize = sz;
            if (_o.Offscreen) { WindowStartupLocation = WindowStartupLocation.Manual; ShowInTaskbar = false; Left = -32000; Top = -32000; }
#endif
        }

        if (_o.Preview) { await RunPreviewAsync(); return; }

        ApplyHeader("ห้องสอบ", 0);
        Lobby.ShowStatus("กำลังเชื่อมต่อ Server…");
        _phase = Phase.Lobby;
        _tick.Start();
        await PollOnceAsync();
        _poll.Start();

        if (!string.IsNullOrEmpty(_o.Script)) _ = RunScriptAsync(_o.Script);
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        // ปิดไม่ได้ระหว่างสอบ (Alt+F4 ฯลฯ) - ออกได้เฉพาะ ExitSelf() หรือโหมด --windowed
        if (!_allowClose && !_o.Windowed) e.Cancel = true;
    }

    /// <summary>exit code ที่ Shell ใช้บอก AgentTray ว่า "รอบจบแล้ว ปิดเองตามปกติ" (Tray ต้องไม่เปิดซ้ำ) - ต้องตรงกับ ExamShellLauncher.RoundEndedExitCode</summary>
    public const int RoundEndedExitCode = 10;

    private void ExitSelf(int exitCode = 0)
    {
        _allowClose = true;
        _poll.Stop();
        _tick.Stop();
        _sync?.Dispose();
        Application.Current.Shutdown(exitCode);
    }

    private void OnDeactivated(object? sender, EventArgs e)
    {
        if (_phase != Phase.Question || _timeUpHandled || _api is null || _exam is null) return;
        if (DateTime.UtcNow - _lastFocusReport < TimeSpan.FromSeconds(10)) return;
        _lastFocusReport = DateTime.UtcNow;
        _ = _api.PostAsync("/api/exam/agent/events", new { roundId = _exam.RoundId, type = "FocusLost", detail = "Exam Shell เสียโฟกัส" }, 10);
    }

    // ================================================================= poll รอบสอบ

    private async Task PollOnceAsync()
    {
        if (_polling) return;
        _polling = true;
        try
        {
            if (_api is null)
            {
                _id = await ShellBootstrap.ResolveAsync(_o);
                if (_id is null)
                {
                    Lobby.SetFooter("ไม่พบรหัสเครื่อง (ClientGuid) กรุณาแจ้งครู");
                    return;
                }
                _api = new ExamApi(_id.Guid, _id.Urls, () => ShellBootstrap.RefreshUrlsAsync(_o));
                // P2-E7: เริ่มต้นถามเวลา Server หลายครั้งติด เพื่อได้ตัวอย่าง RTT ต่ำสุดตั้งแต่ต้น
                for (var i = 0; i < 4; i++) await _api.ProbeTimeAsync();
            }
            else await _api.ProbeTimeAsync();   // ทุก poll: ตัวอย่างใหม่ 1 ตัว (ExamClock เลือกตัว RTT ต่ำสุดจาก 10 ล่าสุด)

            var r = await _api.GetAsync("/api/exam/agent/current");
            Conn.ReportConnected(r.Reachable);   // ConnectionBar: หลุดเกิน 8 วิถึงเปลี่ยน (กันกระพริบ)
            if (!r.Ok)
            {
                if (r.Error == "module_disabled") { await OnNullExamAsync(); return; }
                OnPollFailed(r);
                return;
            }
            Lobby.SetFooter(null);

            var exam = r.As<CurrentResponse>()?.Exam;
            if (exam is null)
            {
                await OnNullExamAsync();
                return;
            }
            _nullStreak = 0;
            await OnExamAsync(exam);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"poll: {ex}");
        }
        finally
        {
            _polling = false;
        }
    }

    private void OnPollFailed(ApiResult r)
    {
        if (_phase == Phase.Lobby) Lobby.SetFooter(ErrorMessages.For(r));
    }

    /// <summary>exam = null: ไม่ได้อยู่ในรอบ/รอบจบแล้ว -> ปิดตัวเอง (ต้องเห็น 2 ครั้งติด กันสะดุดชั่วคราว)</summary>
    private Task OnNullExamAsync()
    {
        _nullStreak++;
        if (_nullStreak >= 2) ExitSelf(RoundEndedExitCode);
        return Task.CompletedTask;
    }

    private async Task OnExamAsync(ExamInfo exam)
    {
        ExamClock.Sync(exam.ServerNowUtc);
        _exam = exam;
        if (exam.EndsAtUtc is { } end) _endsAtUtc = ExamClock.Utc(end);

        // รอบใหม่ (หรือครูย้ายเครื่องเข้ารอบอื่น) = เริ่มระบุตัวใหม่หมด
        if (_roundIdSeen != -1 && _roundIdSeen != exam.RoundId)
        {
            ResetForNewRound();
        }
        _roundIdSeen = exam.RoundId;

        ApplyHeader(exam.Title, exam.DurationMinutes);
        ApplyQuestionHeader(exam);
        await UpdateLogoAsync(exam);

        switch (_phase)
        {
            case Phase.Lobby:
            case Phase.Boot:
                if (_ident is null)
                {
                    if (!_identifying && DateTime.UtcNow >= _nextIdentifyRetry) await IdentifyAsync(null, probe: true);
                }
                else if (exam.State == "Running")
                {
                    await StartQuestionsAsync();
                }
                break;

            case Phase.End:
                // ครูประกาศคะแนนทีหลังได้ - ถามผลซ้ำเป็นระยะ (เฉพาะที่ส่งเอง; หมดเวลาไม่โชว์คะแนน)
                if (!_endIsTimeUp && _ident is not null && DateTime.UtcNow - _lastResultFetch > TimeSpan.FromSeconds(10))
                {
                    _lastResultFetch = DateTime.UtcNow;
                    var rr = await _api!.GetAsync($"/api/exam/agent/attempts/{_ident.AttemptId}/result");
                    if (rr.Ok) End.UpdateResult(rr.As<ResultDto>());
                }
                break;
        }
    }

    private void ResetForNewRound()
    {
        _sync?.Dispose();
        _sync = null;
        _ident = null;
        _endsAtUtc = null;
        _cd.Stop();
        _lastCdSecs = -1;
        _timeUpHandled = false;
        _submitting = false;
        _endIsTimeUp = false;
        _startingQuestions = false;
        _lastSaved = null;
        _pending = 0;
        _offline = false;
        CloseOverlays();
        ShowPhase(Phase.Lobby);
        Lobby.SetNotice(null);
        Lobby.ShowStatus("กำลังเชื่อมต่อ…");
    }

    // ================================================================= ระบุตัว

    /// <summary>
    /// POST /identify · probe=true คือถามเงียบๆ ตอนเข้าจอ: ถ้ามี attempt ค้าง (รีบูต) จะต่อให้เลย, ถ้าต้องล็อกอิน/กรอกข้อมูล
    /// ก็จะได้ 401/400 แล้วโชว์ฟอร์มที่ถูกต้อง
    /// </summary>
    private async Task IdentifyAsync((string name, string school, string seat)? guest, bool probe, (string id, string pw)? cred = null)
    {
        if (_api is null || _exam is null || _identifying) return;
        _identifying = true;
        try
        {
            var r = await _api.PostAsync("/api/exam/agent/identify", new
            {
                roundId = _exam.RoundId,
                mode = _exam.IdentityMode,
                fullName = guest?.name,
                school = guest?.school,
                seatNo = guest?.seat,
                // P2-E3 ถามรหัสทุกครั้ง: Server ตรวจรหัสที่กรอกเสมอ แม้มี attempt/session ค้างอยู่ (probe เงียบไม่ส่ง = ได้ login_required)
                identifier = cred?.id,
                password = cred?.pw
            });

            if (r.Ok)
            {
                var ident = r.As<IdentifyResponse>();
                if (ident is null) { Lobby.ShowStatus("ข้อมูลจาก Server ไม่ถูกต้อง", "กำลังลองใหม่…"); _nextIdentifyRetry = DateTime.UtcNow.AddSeconds(5); return; }
                Lobby.SetNotice(null);
                await OnIdentifiedAsync(ident);
                return;
            }

            if (!r.Reachable)
            {
                Lobby.SetFooter(ErrorMessages.For(r));
                if (!probe) Lobby.SetNotice(ErrorMessages.For(r));
                Lobby.LoginForm.IsBusy = false;
                Lobby.SetGuestBusy(false);
                return;
            }

            // probe เงียบๆ ทุก 3 วิ: ถ้าฟอร์มที่ต้องแสดงอยู่หน้าจอแล้ว ห้ามแตะซ้ำ (เดิม ShowLogin ล้างแถบแดง/รหัสผ่านที่พิมพ์ + ดึง focus กลับช่องแรกทุกรอบ)
            if (probe && ((r.Error == "login_required" && _exam.SignInAvailable && Lobby.IsLoginShown) || (r.Error == "info_required" && Lobby.IsGuestShown)))
            {
                return;
            }

            switch (r.Error)
            {
                case "login_required":
                    if (!_exam.SignInAvailable) { ShowBlocked(ErrorMessages.For(new ApiResult(true, 409, "signin_disabled", null, null))); break; }
                    Lobby.SetNotice(null);
                    Lobby.LoginForm.ShowLogin();
                    Lobby.ShowLogin();
                    break;
                case "info_required":
                    Lobby.SetNotice(probe ? null : ErrorMessages.For(r));
                    Lobby.ShowGuest();
                    break;
                case "invalid_credentials":
                    Lobby.ShowLogin();
                    Lobby.LoginForm.ShowError(ErrorMessages.For(r));
                    break;
                case "student_already_attempted":
                    Lobby.SetNotice(ErrorMessages.For(r));
                    if (!Lobby.IsLoginShown) Lobby.LoginForm.ShowLogin();
                    Lobby.ShowLogin();
                    break;
                default:
                    // machine_taken / not_in_round / signin_disabled / empty_exam / อื่นๆ: โชว์เป็นสถานะ แล้วลองใหม่ทุก 10 วิ
                    ShowBlocked(ErrorMessages.For(r));
                    break;
            }
        }
        finally
        {
            _identifying = false;
        }
    }

    private void ShowBlocked(string message)
    {
        Lobby.SetNotice(null);
        Lobby.ShowStatus("เข้าสอบไม่ได้", message);
        _nextIdentifyRetry = DateTime.UtcNow.AddSeconds(10);
    }

    private async Task OnIdentifiedAsync(IdentifyResponse ident)
    {
        _ident = ident;
        ExamClock.Sync(ident.Round.ServerNowUtc);
        if (ident.Round.EndsAtUtc is { } end) _endsAtUtc = ExamClock.Utc(end);

        if (ident.State != "InProgress")
        {
            // กลับมาตอนส่งไปแล้ว/หมดเวลาไปแล้ว (รีบูตหลังส่ง)
            await EnterEndFromServerStateAsync(ident.State);
            return;
        }

        var sub = ident.Identity.Kind switch
        {
            "Student" => ident.Identity.StudentCode,
            "GuestInfo" => string.Join(" · ", new[] { ident.Identity.School, string.IsNullOrEmpty(ident.Identity.SeatNo) ? null : $"ที่นั่ง {ident.Identity.SeatNo}" }.Where(s => !string.IsNullOrEmpty(s))),
            _ => null
        };
        Lobby.ShowWaiting(ident.Identity.DisplayName, sub, ident.QuestionCount, _exam?.DurationMinutes ?? 0, ident.NoBacktrack, ident.Resumed);

        if (ident.Round.State == "Running" || _exam?.State == "Running") await StartQuestionsAsync();
    }

    private async Task HandleLoginAsync(string identifier, string password, bool force)
    {
        if (_api is null) return;
        var form = Lobby.LoginForm;
        if (!force && (string.IsNullOrWhiteSpace(identifier) || string.IsNullOrEmpty(password)))
        {
            form.ShowError("กรุณากรอกรหัสนักเรียน/เมล และรหัสผ่าน");
            return;
        }

        _lastLoginId = identifier;
        _lastLoginPw = password;
        form.IsBusy = true;
        var r = await _api.PostAsync("/api/students/login", new { clientGuid = _api.ClientGuid, machineName = _id?.MachineName, identifier, password, force });
        form.IsBusy = false;
        await ApplyLoginResultAsync(r);
    }

    private async Task ApplyLoginResultAsync(ApiResult r)
    {
        var form = Lobby.LoginForm;
        if (!r.Reachable) { form.ShowError("ติดต่อ Server ไม่ได้ กรุณาลองใหม่อีกครั้ง"); return; }
        var res = r.As<StudentLoginResult>();
        switch (res?.Status)
        {
            case "Success":
                var pw = _lastLoginPw;
                _lastLoginPw = null;
                await IdentifyAsync(null, probe: false, (_lastLoginId ?? "", pw ?? ""));
                break;
            case "InvalidCredentials": form.ShowError(res.Reason == "not_found" ? StudentLoginForm.NotFoundMessage : "รหัสนักเรียนหรือรหัสผ่านไม่ถูกต้อง"); break;
            case "Locked": form.ShowLocked(); break;
            case "LoggedInElsewhere": form.ShowLoggedInElsewhere(res.OtherMachineName, res.CanForce); break;
            case "MustChangePassword":
                _pendingToken = res.PendingToken;
                form.ShowMustChangePassword($"สวัสดี {res.FullName} · กรุณาตั้งรหัสผ่านใหม่ก่อนใช้งาน", res.PasswordMinLength > 0 ? res.PasswordMinLength : 6);
                break;
            default:
                form.ShowError(!string.IsNullOrWhiteSpace(res?.Error) ? res!.Error! : ErrorMessages.For(r));
                break;
        }
    }

    private async Task HandleChangePasswordAsync(string newPw, string confirm)
    {
        if (_api is null || string.IsNullOrEmpty(_pendingToken)) return;
        var form = Lobby.LoginForm;
        if (newPw != confirm) { form.ShowChangePasswordError("รหัสผ่านใหม่สองช่องไม่ตรงกัน"); return; }
        form.IsBusy = true;
        var r = await _api.PostAsync("/api/students/change-password", new { pendingToken = _pendingToken, newPassword = newPw, confirmPassword = confirm });
        form.IsBusy = false;
        if (!r.Reachable) { form.ShowChangePasswordError("ติดต่อ Server ไม่ได้ กรุณาลองใหม่อีกครั้ง"); return; }
        var res = r.As<StudentLoginResult>();
        if (res?.Status == "Success")
        {
            _pendingToken = null;
            await IdentifyAsync(null, probe: false, (_lastLoginId ?? "", newPw));
        }
        else
        {
            form.ShowChangePasswordError(!string.IsNullOrWhiteSpace(res?.Error) ? res!.Error! : "เปลี่ยนรหัสผ่านไม่สำเร็จ กรุณาแจ้งครู");
        }
    }

    private void OnGuestSubmitted(string name, string school, string seat)
    {
        if (name.Length == 0 || school.Length == 0 || seat.Length == 0)
        {
            Lobby.SetNotice(ErrorMessages.For(new ApiResult(true, 400, "info_required", null, null)));
            return;
        }
        Lobby.SetGuestBusy(true);
        _ = IdentifyAsync((name, school, seat), probe: false).ContinueWith(_ => Dispatcher.BeginInvoke(() => Lobby.SetGuestBusy(false)));
    }

    // ================================================================= โจทย์

    private async Task StartQuestionsAsync()
    {
        if (_api is null || _ident is null || _startingQuestions || _phase == Phase.Question) return;
        _startingQuestions = true;
        try
        {
            var r = await _api.GetAsync($"/api/exam/agent/attempts/{_ident.AttemptId}/questions");
            if (r.Ok)
            {
                var data = r.As<QuestionsResponse>();
                if (data is null || data.Questions.Count == 0) { Lobby.SetNotice("โหลดโจทย์ไม่สำเร็จ กำลังลองใหม่"); return; }

                ExamClock.Sync(data.ServerNowUtc);
                if (data.EndsAtUtc is { } end) _endsAtUtc = ExamClock.Utc(end);

                _sync?.Dispose();
                _sync = new AnswerSync(_api, _ident.AttemptId);
                _sync.Saved += t => Dispatcher.BeginInvoke(() => { _lastSaved = t; RefreshSaveText(); });
                _sync.PendingChanged += n => Dispatcher.BeginInvoke(() => { _pending = n; RefreshSaveText(); });
                _sync.OfflineChanged += off => Dispatcher.BeginInvoke(() => { _offline = off; RefreshSaveText(); });
                _sync.Terminal += code => Dispatcher.BeginInvoke(async () => await OnSyncTerminalAsync(code));
                _sync.Dropped += (code, msg) => Dispatcher.BeginInvoke(() => ShowToast(msg, warn: true));

                if (_exam is not null) ApplyQuestionHeader(_exam); else Question.SetHeader(_ident.Round.Title, null, null);
                Question.SetExaminee(_ident.Identity.DisplayName, string.Join(" · ", new[] { _ident.Identity.StudentCode, _id?.MachineName ?? Environment.MachineName }.Where(s => !string.IsNullOrEmpty(s))));
                Question.Load(data.Questions.Select(q => new QuestionState(q)), data.NoBacktrack, data.CurrentIndex);
                RefreshSaveText();
                ShowPhase(Phase.Question);
                OnTick();
                return;
            }

            switch (r.Error)
            {
                case "round_not_started": break;   // ยังรอ (state ใน poll อาจเพิ่งเปลี่ยน) - poll รอบหน้าลองใหม่
                case "time_up": await EnterTimeUpAsync(); break;
                case "attempt_finished":
                case "round_ended":
                    await EnterEndFromServerStateAsync(ReadState(r) ?? "Submitted");
                    break;
                default:
                    if (r.Reachable) Lobby.SetNotice(ErrorMessages.For(r));
                    else Lobby.SetFooter(ErrorMessages.For(r));
                    break;
            }
        }
        finally
        {
            _startingQuestions = false;
        }
    }

    private static string? ReadState(ApiResult r)
    {
        try
        {
            if (string.IsNullOrEmpty(r.Body)) return null;
            using var doc = JsonDocument.Parse(r.Body);
            return doc.RootElement.TryGetProperty("state", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
        }
        catch { return null; }
    }

    private async Task<ImageSource?> LoadImageAsync(string path)
    {
        if (_api is null) return null;
        var bytes = await _api.GetBytesAsync(path);
        if (bytes is null) return null;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = new MemoryStream(bytes);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }

    private void RefreshSaveText()
    {
        string text;
        if (_offline) text = _pending > 0 ? $"⚠ ต่อ Server ไม่ได้ · เก็บไว้รอส่ง {_pending} รายการ" : "⚠ ต่อ Server ไม่ได้";
        else if (_pending > 0) text = "กำลังบันทึก…";
        else text = _lastSaved is { } t ? $"บันทึกแล้ว {t:HH:mm:ss}" : "";
        Question.SetSaveStatus(text);
    }

    // ================================================================= เวลา

    private void ApplyHeader(string title, int minutes)
    {
        Lobby.HeaderBar.SetTitle(title, minutes);
        End.HeaderBar.SetTitle(title, minutes);
        UpdateClock(force: true);
    }

    /// <summary>มุมขวาหัวจอ: ชื่อเครื่อง · วันเวลา (เวลาไทย) - อัปเดตเมื่อนาทีเปลี่ยน</summary>
    private void UpdateClock(bool force = false)
    {
        var text = $"{_id?.MachineName ?? _o.MachineName ?? Environment.MachineName} · {ThaiTime.Format(ExamClock.WallLocalNow)}";
        if (!force && text == _clockText) return;
        _clockText = text;
        Lobby.HeaderBar.SetRight(text);
        End.HeaderBar.SetRight(text);
    }

    /// <summary>ดึง/ล้างโลโก้ตาม poll.exam (showLogo + logoStamp) แล้วส่งให้ทุกจอที่มีหัว</summary>
    private async Task UpdateLogoAsync(ExamInfo exam)
    {
        if (!exam.ShowLogo)
        {
            if (_logoShown) { SetLogo(null); _logoShown = false; _logoStamp = null; }
            return;
        }
        if (_logoShown && _logoStamp == exam.LogoStamp) return;
        var img = await LoadImageAsync("/api/exam/agent/logo");
        if (img is null) return;   // โหลดไม่ได้ = รอ poll รอบหน้า (ไม่มีโลโก้ก็ไม่กระทบการสอบ)
        SetLogo(img);
        _logoShown = true;
        _logoStamp = exam.LogoStamp;
    }

    private void SetLogo(ImageSource? img)
    {
        Lobby.HeaderBar.SetLogo(img);
        End.HeaderBar.SetLogo(img);
        Question.SetLogo(img);
    }

    private void FillConnectionDetails()
    {
        Conn.Details = new List<KeyValuePair<string, string>>
        {
            new("Server", _api?.ActiveBase ?? "-"),
            new("เครื่อง", _id?.MachineName ?? _o.MachineName ?? Environment.MachineName),
            new("เวอร์ชัน", typeof(ShellWindow).Assembly.GetName().Version?.ToString(3) ?? "-"),
        };
    }

    private void OnTick()
    {
        UpdateClock();
        if (!_o.Windowed && IsVisible && !IsActive && (_phase == Phase.Question || _phase == Phase.Lobby || _phase == Phase.End))
        {
            // กันหน้าต่างอื่นแทรกขึ้นมา (Agent ปิดโปรแกรมอื่นอยู่แล้ว ตัวนี้เป็นด่านสำรอง)
            Topmost = true;
            Activate();
        }

        UpdateCountdown();   // สำรอง: ปกติ _cd ปลุกตรงขอบวินาทีเอง
    }

    /// <summary>
    /// P2-E7 นาฬิกานับถอยหลัง: วินาทีที่เหลือ = ceil(endsAtUtc − เวลา Server ที่ประมาณด้วย ExamClock) (ไม่ใช้เวลาเครื่อง)
    /// ทุกเครื่องปัดแบบเดียวกัน และเปลี่ยนตัวเลขตรงขอบวินาทีของเวลา Server (ตั้งปลุกครั้งถัดไปให้ตรงขอบ) จึงเปลี่ยนพร้อมกันทุกจอ
    /// ไม่มีป้ายเตือน 5 นาทีแล้ว - ตัวเลขเปลี่ยนเป็นเหลือง (&lt; 5 นาที) / แดง (&lt; 1 นาที) เอง
    /// </summary>
    private void UpdateCountdown()
    {
        if (_phase != Phase.Question || _endsAtUtc is null || _timeUpHandled) { _cd.Stop(); return; }
        var secs = ExamClock.RemainingSeconds(_endsAtUtc.Value, out var remaining);
        if (secs != _lastCdSecs) { _lastCdSecs = secs; Question.SetCountdown(secs); }
        if (remaining <= TimeSpan.Zero) { _cd.Stop(); _ = EnterTimeUpAsync(); return; }
        // ตัวเลขถัดไปจะเปลี่ยนเมื่อเหลือ = จำนวนเต็มวินาที: รออีก (เศษของวินาที) นี้
        var frac = remaining.TotalMilliseconds % 1000;
        if (frac < 1) frac = 1000;
        _cd.Interval = TimeSpan.FromMilliseconds(frac + 1);
        _cd.Start();
    }

    /// <summary>หัวจอทำโจทย์: text1 = ชื่อชุดสอบ · text2 = คำอธิบายชุด (ไม่มี = ชื่อรอบถ้าต่างจากชื่อชุด) · สีแถบจากชุดสอบ</summary>
    private void ApplyQuestionHeader(ExamInfo exam)
    {
        var t1 = string.IsNullOrWhiteSpace(exam.SetTitle) ? exam.Title : exam.SetTitle!;
        var t2 = !string.IsNullOrWhiteSpace(exam.SetDescription) ? exam.SetDescription!.Trim().Replace("\r", " ").Replace("\n", " ")
            : !string.Equals(exam.Title, t1, StringComparison.Ordinal) ? exam.Title : null;
        Question.SetHeader(t1, t2, exam.HeaderColor);
    }

    private void LogFlip(string text)
    {
        // เวลาจริงของเครื่อง (ไม่ผ่านตัวจำลองเพี้ยน) ไว้เทียบข้าม Shell + เวลาที่ ExamClock ประมาณ + เวลาติดผนังที่ (จำลอง) เพี้ยน
        _scriptLog.Add($"flip realUtc={DateTime.UtcNow:HH:mm:ss.fff} est={ExamClock.NowUtc:HH:mm:ss.fff} wall={ExamClock.Source.WallUtcNow:HH:mm:ss.fff} text={text}");
    }

    private void ShowToast(string text, bool warn)
    {
        ToastText.Text = text;
        Toast.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    // ================================================================= ส่ง / จบ

    private void OpenConfirm()
    {
        if (_timeUpHandled || _submitting) return;
        var qs = Question.Questions;
        var missing = qs.Select((q, i) => (q, i)).Where(x => !x.q.Answered).Select(x => x.i + 1).ToList();
        // q11: "ตอบแล้ว N จาก M ข้อ · ยังไม่ตอบ: ข้อ 7, 22" (ส่วนยังไม่ตอบเป็นตัวหนาสีแดง)
        ConfirmCountRun.Text = $"ตอบแล้ว {qs.Count - missing.Count} จาก {qs.Count} ข้อ" + (missing.Count == 0 ? "" : " · ");
        ConfirmMissingRun.Text = missing.Count == 0 ? "" : "ยังไม่ตอบ: ข้อ " + string.Join(", ", missing);
        ConfirmError.Visibility = Visibility.Collapsed;
        ConfirmSend.IsEnabled = true;
        ConfirmBack.IsEnabled = true;
        ConfirmOverlay.Visibility = Visibility.Visible;
    }

    private void ConfirmBack_Click(object sender, RoutedEventArgs e)
    {
        if (!_submitting) ConfirmOverlay.Visibility = Visibility.Collapsed;
    }

    private async void ConfirmSend_Click(object sender, RoutedEventArgs e) => await SubmitAsync();

    private async Task SubmitAsync()
    {
        if (_api is null || _ident is null || _submitting) return;
        _submitting = true;
        ConfirmSend.IsEnabled = false;
        ConfirmBack.IsEnabled = false;
        ConfirmError.Visibility = Visibility.Collapsed;
        try
        {
            Question.CommitText();
            // คำตอบต้องถึง Server ครบก่อนสั่งส่ง (ไม่งั้นข้อที่ค้างอยู่ในคิวจะหายจากผลสอบ)
            if (_sync is not null && !await _sync.FlushAsync(TimeSpan.FromSeconds(15)))
            {
                ConfirmError.Text = $"ยังส่งคำตอบขึ้น Server ไม่ครบ ({_sync.PendingCount} รายการ) กรุณาตรวจเครือข่ายแล้วกดส่งอีกครั้ง";
                ConfirmError.Visibility = Visibility.Visible;
                return;
            }
            if (_phase != Phase.Question) return;   // ระหว่างรอ flush อาจเข้าสู่จอหมดเวลาไปแล้ว

            var r = await _api.PostAsync($"/api/exam/agent/attempts/{_ident.AttemptId}/submit", new { }, 15);
            if (r.Ok)
            {
                var res = r.As<ResultDto>();
                var answered = Question.AnsweredCount;
                var total = Question.Total;
                _sync?.Dispose();
                _sync = null;
                ConfirmOverlay.Visibility = Visibility.Collapsed;
                _endIsTimeUp = false;
                _lastResultFetch = DateTime.UtcNow;
                End.ShowSubmitted(DateTime.Now, answered, total, res);
                ShowPhase(Phase.End);
                return;
            }
            if (r.Error == "time_up" || r.Error == "round_ended" || r.Error == "attempt_finished")
            {
                ConfirmOverlay.Visibility = Visibility.Collapsed;
                await OnSyncTerminalAsync(r.Error);
                return;
            }
            ConfirmError.Text = ErrorMessages.For(r);
            ConfirmError.Visibility = Visibility.Visible;
        }
        finally
        {
            _submitting = false;
            ConfirmSend.IsEnabled = true;
            ConfirmBack.IsEnabled = true;
        }
    }

    private async Task OnSyncTerminalAsync(string code)
    {
        if (code == "time_up") await EnterTimeUpAsync();
        else await EnterEndFromServerStateAsync(null);
    }

    /// <summary>เวลาหมด: ล็อกจอทำข้อสอบ ส่งคำตอบค้างให้ทัน (Server มีเวลาผ่อนผัน) แล้วรอ Server ปิด attempt เป็น TimedOut</summary>
    private async Task EnterTimeUpAsync()
    {
        if (_timeUpHandled) return;
        _timeUpHandled = true;
        CloseOverlays();
        Question.SetInputEnabled(false);
        Question.CommitText();

        var answered = Question.Total > 0 ? Question.AnsweredCount : -1;
        var total = Question.Total > 0 ? Question.Total : -1;
        _endIsTimeUp = true;
        End.ShowTimeUp(answered, total, _exam?.CollectFilesOnEnd ?? false, finalizing: true);
        ShowPhase(Phase.End);

        if (_sync is not null) await _sync.FlushAsync(TimeSpan.FromSeconds(10));
        _sync?.Dispose();
        _sync = null;

        // รอ Server ปิดข้อสอบให้ (RoundWorker) - ถามผลไม่เกิน ~30 วิ แล้วโชว์ว่าส่งให้แล้วต่อให้ยังไม่ยืนยัน
        for (var i = 0; i < 20 && _api is not null && _ident is not null; i++)
        {
            var r = await _api.GetAsync($"/api/exam/agent/attempts/{_ident.AttemptId}/result");
            if (r.Ok && r.As<ResultDto>() is { } res && res.State != "InProgress") break;
            await Task.Delay(1500);
        }
        End.ShowTimeUp(answered, total, _exam?.CollectFilesOnEnd ?? false, finalizing: false);
    }

    /// <summary>กลับมา/โดนบังคับจบโดยที่ attempt ปิดไปแล้ว: ถามผลจาก Server แล้วเลือกจอ (ส่งแล้ว/หมดเวลา)</summary>
    private async Task EnterEndFromServerStateAsync(string? state)
    {
        CloseOverlays();
        _sync?.Dispose();
        _sync = null;
        ResultDto? res = null;
        if (_api is not null && _ident is not null)
        {
            var r = await _api.GetAsync($"/api/exam/agent/attempts/{_ident.AttemptId}/result");
            if (r.Ok) res = r.As<ResultDto>();
        }
        state = res?.State ?? state;
        _timeUpHandled = true;
        _lastResultFetch = DateTime.UtcNow;
        if (state == "TimedOut")
        {
            _endIsTimeUp = true;
            End.ShowTimeUp(-1, -1, _exam?.CollectFilesOnEnd ?? false, finalizing: false);
        }
        else
        {
            _endIsTimeUp = false;
            End.ShowSubmitted(res?.SubmittedAt is { } t ? ExamClock.Utc(t).ToLocalTime() : DateTime.Now, -1, -1, res);
        }
        ShowPhase(Phase.End);
    }

    // ================================================================= ยกมือ (ผ่าน Agent local API เหมือน AgentTray)

    private void BuildHandReasons()
    {
        for (var i = 0; i < HandReasonTexts.Length; i++)
        {
            var idx = i;
            var b = new ToggleButton { Content = HandReasonTexts[i], Style = (Style)FindResource("ExamOption"), Margin = new Thickness(0, 0, 0, 8), FontSize = 15 };
            b.Click += (_, _) => SelectHandReason(idx);
            HandReasons.Children.Add(b);
        }
    }

    private void SelectHandReason(int idx)
    {
        _handReason = idx;
        for (var i = 0; i < HandReasons.Children.Count; i++) ((ToggleButton)HandReasons.Children[i]).IsChecked = i == idx;
    }

    /// <summary>
    /// ตัวคูณเดียวกับจอทำโจทย์ (min(กว้าง/1920, สูง/1080)) · ขยาย ConnectionBar + การ์ดล็อกอิน/รอ/จบ/ยกมือ/ยืนยัน
    /// ให้อ่านออกจากระยะไกลบนจอ 1080p (เดิมอยู่ขนาดคงที่ ~420px)
    /// </summary>
    private void ApplyShellScale()
    {
        if (Root.ActualWidth <= 0 || Root.ActualHeight <= 0) return;
        var s = Math.Clamp(Math.Min(Root.ActualWidth / 1920.0, Root.ActualHeight / 1080.0), 0.6, 1.5);
        var bar = Math.Max(1.0, s * 1.3);
        Conn.LayoutTransform = new System.Windows.Media.ScaleTransform(bar, bar);
        var card = Math.Max(0.9, s * 1.5);
        Lobby.ApplyScale(card);
        End.ApplyScale(card);
        var ov = Math.Max(0.9, s * 1.35);
        ConfirmCard.LayoutTransform = new System.Windows.Media.ScaleTransform(ov, ov);
        HandCard.LayoutTransform = new System.Windows.Media.ScaleTransform(ov, ov);
    }

    private void OpenHand()
    {
        _handReason = -1;
        SelectHandReason(0);
        HandNote.Text = "";
        HandMessage.Visibility = Visibility.Collapsed;
        HandSend.IsEnabled = true;
        HandOverlay.Visibility = Visibility.Visible;
    }

    private void HandClose_Click(object sender, RoutedEventArgs e) => HandOverlay.Visibility = Visibility.Collapsed;

    private async void HandSend_Click(object sender, RoutedEventArgs e) => await SendHandAsync();

    private async Task SendHandAsync()
    {
        if (_handReason < 0) return;
        HandSend.IsEnabled = false;
        string msg;
        var ok = false;
        try
        {
            var note = string.IsNullOrWhiteSpace(HandNote.Text) ? null : HandNote.Text.Trim();
            using var resp = await _agentHttp.PostAsJsonAsync(_o.AgentUrl.TrimEnd('/') + "/raisehand/send", new { reason = HandReasonTexts[_handReason], note });
            var body = await resp.Content.ReadFromJsonAsync<RaiseHandResponse>(Json.Options);
            if (body is { Success: true })
            {
                ok = true;
                msg = body.QueuePosition is int p ? $"ยกมือแล้ว ครูจะมาช่วย (คิวที่ {p})" : "ยกมือแล้ว ครูจะมาช่วย";
            }
            else if (body?.CooldownSecondsRemaining is int s && s > 0) msg = $"เพิ่งยกมือไป กรุณารออีก {s} วินาที";
            else msg = string.IsNullOrWhiteSpace(body?.Error) ? "ยกมือไม่สำเร็จ กรุณาลองใหม่" : body!.Error!;
        }
        catch
        {
            msg = "ติดต่อโปรแกรมในเครื่อง (Agent) ไม่ได้\nลองใหม่อีกครั้ง หรือเรียกครูด้วยวิธีอื่น";
        }
        HandMessage.Text = msg;
        HandMessage.Foreground = (Brush)FindResource(ok ? "Brush.Status.Online" : "Brush.Danger.Default");
        HandMessage.Visibility = Visibility.Visible;
        HandCancelRaise.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
        HandSend.IsEnabled = true;
    }

    private async void HandCancelRaise_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            using var resp = await _agentHttp.PostAsync(_o.AgentUrl.TrimEnd('/') + "/raisehand/cancel", null);
            HandMessage.Text = resp.IsSuccessStatusCode ? "ยกเลิกการยกมือแล้ว" : "ยกเลิกไม่สำเร็จ";
        }
        catch
        {
            HandMessage.Text = "ติดต่อโปรแกรมในเครื่อง (Agent) ไม่ได้";
        }
        HandCancelRaise.Visibility = Visibility.Collapsed;
    }

    private sealed class RaiseHandResponse
    {
        public bool Success { get; set; }
        public string? Error { get; set; }
        public int? CooldownSecondsRemaining { get; set; }
        public int? QueuePosition { get; set; }
    }

    // ================================================================= สลับจอ

    private void ShowPhase(Phase p)
    {
        _phase = p;
        UIElement shown = p is Phase.Lobby or Phase.Boot ? Lobby : p == Phase.Question ? Question : End;
        var changed = shown.Visibility != Visibility.Visible;
        Lobby.Visibility = p is Phase.Lobby or Phase.Boot ? Visibility.Visible : Visibility.Collapsed;
        Question.Visibility = p == Phase.Question ? Visibility.Visible : Visibility.Collapsed;
        End.Visibility = p == Phase.End ? Visibility.Visible : Visibility.Collapsed;
        if (changed) Motion.FadeIn(shown, Motion.PanelMs);   // เปลี่ยนจอแบบ fade (P2-E3)
    }

    private void CloseOverlays()
    {
        ConfirmOverlay.Visibility = Visibility.Collapsed;
        HandOverlay.Visibility = Visibility.Collapsed;
    }
}
