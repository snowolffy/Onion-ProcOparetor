using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Extensions.Configuration;
using OnionProcOparetor.AgentTray.Models;
using OnionProcOparetor.AgentTray.Services;
using OnionProcOparetor.UI.Controls;
using OnionProcOparetor.UI.Services;

namespace OnionProcOparetor.AgentTray;

/// <summary>
/// จอล็อกอินนักเรียน (WP3-3, 2026-10-31) - ดู doc comment ใน .xaml
///
/// สื่อสารกับ Server 2 ทาง: ผ่าน ClientApiClient (Agent, localhost:8788) เพื่ออ่าน clientGuid/machineName
/// ปัจจุบัน และผ่าน StudentApiClient (Server ตรงๆ) เพื่อ login/logout/เปลี่ยนรหัสผ่าน - ตามที่
/// StudentAuthEndpoints.cs (WP3-1) ตั้งใจออกแบบไว้ (AgentTray ยิงตรง ไม่ผ่าน Agent loopback)
/// </summary>
public partial class StudentLoginWindow : Window
{
    private readonly ClientApiClient _agentApiClient;
    private readonly StudentApiClient _studentApiClient;
    private readonly DispatcherTimer _clockTimer;
    private readonly DispatcherTimer _connectivityTimer;

    private bool _allowClose;
    private string? _pendingToken;
    private bool _emergencyCodeConfigured;

    /// <summary>ยิงทันทีที่ login/เปลี่ยนรหัสผ่านสำเร็จ - ก่อนที่ ForceClose() ตัวเองทำงาน (App.xaml.cs ฟังไว้อัปเดตสถานะ + toast + tray menu)</summary>
    public event Action<StudentDto, int?>? LoginSucceeded;

    /// <summary>ยิงตอนกด "สำหรับครู: Staff session" - App.xaml.cs เป็นคนเปิด StaffSessionStartWindow (ไม่ทำที่นี่เพื่อไม่ให้หน้าต่างนี้รู้จัก StaffSessionStartWindow เลย)</summary>
    public event Action? StaffSessionRequested;

    /// <summary>
    /// ยิงทันทีที่ปลดด้วยรหัสฉุกเฉินสำเร็จ (WP3-4b, 2026-10-31) - App.xaml.cs ฟังไว้ปิดจอนี้ทันที แทนที่
    /// จะรอ Worker.cs ส่ง SignInStatus รอบถัดไป (ปกติ <=10 วิ อยู่แล้วจาก ScanRunningProcessesAsync แต่
    /// action ที่ครูเพิ่งกดเองควรได้ feedback ทันทีกว่านั้น)
    /// </summary>
    public event Action? EmergencyUnlockSucceeded;

    /// <summary>
    /// โหมดตรวจ UI เท่านั้น (--ui-preview=student-login --server-down) - จำลองสถานะ "ติดต่อ Server
    /// ไม่ได้" + "ตั้งค่ารหัสฉุกเฉินไว้แล้ว" โดยไม่ต้องมี Agent จริงรันอยู่ (เครื่อง dev นี้รัน Agent จริง
    /// ไม่ได้ - ต้องเป็น LocalSystem/HKLM) ไม่ได้ #if DEBUG เพราะเป็นแค่ property เปล่าๆ ไม่มีผลอะไรถ้า
    /// ไม่ถูกตั้ง (เหมือน Console/DashboardWindow.PreviewMode ที่ก็เป็น public property ธรรมดาเช่นกัน
    /// ส่วนจุดที่ set ค่านี้ใน App.xaml.cs ถึงจะ #if DEBUG)
    ///
    /// Custom setter (ไม่ใช่ auto-property เฉยๆ) โดยตั้งใจ: App.xaml.cs ตั้งค่านี้ผ่าน object
    /// initializer (`new StudentLoginWindow(...) { PreviewForceServerDown = ... }`) ซึ่ง C# รัน
    /// setter "หลัง" constructor ทำงานเสร็จแล้วเท่านั้น - ถ้าเป็น auto-property เฉยๆ
    /// RefreshEmergencyAndConnectivityStateAsync() ที่เรียกจาก constructor จะยิงไปแล้วด้วยค่า false
    /// (default) ก่อนที่ object initializer จะทันตั้งเป็น true เลย (บั๊กจริงที่เจอตอนถ่ายภาพ
    /// --server-down ครั้งแรก - ได้ภาพเหมือนปกติทุกอย่าง ไม่มีแบนเนอร์) setter นี้ trigger refresh ซ้ำ
    /// อีกทีให้เอง กันปัญหานี้โดยไม่ต้องเปลี่ยน constructor signature
    /// </summary>
    public bool PreviewForceServerDown
    {
        get => _previewForceServerDown;
        set
        {
            _previewForceServerDown = value;
            _ = RefreshEmergencyAndConnectivityStateAsync();

        // P3-C1: กันคีย์ลัด (Win ทุกแบบ, Alt+Tab, Alt+F4 ฯลฯ) เฉพาะตอนจอนี้แสดงอยู่ · ถอดทันทีเมื่อซ่อน/ปิด
        // (login สำเร็จ/staff session/ปลดฉุกเฉิน ล้วนจบที่ Hide หรือ Close) · โหมด --ui-preview ไม่ติดตั้ง (กันล็อกคีย์เครื่อง dev)
        if (!Environment.GetCommandLineArgs().Any(a => a.StartsWith("--ui-preview", StringComparison.Ordinal)))
        {
            IsVisibleChanged += (_, _) => SyncKeyLock();
            Closed += (_, _) => ReleaseKeyLock();
            Loaded += (_, _) => SyncKeyLock();
        }
        }
    }

    private bool _previewForceServerDown;

    public StudentLoginWindow(ClientApiClient agentApiClient, string? loginScreenMessage)
    {
        InitializeComponent();
        _agentApiClient = agentApiClient;

        var config = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true)
            .Build();
        var serverBaseUrl = config["ServerSettings:BaseUrl"] ?? "http://localhost:8787";
        var fallbackBaseUrl = config["ServerSettings:FallbackBaseUrl"];
        _studentApiClient = new StudentApiClient(serverBaseUrl, fallbackBaseUrl);

        LoginScreenMessageText.Text = loginScreenMessage ?? string.Empty;
        LoginScreenMessageText.Visibility = string.IsNullOrWhiteSpace(loginScreenMessage) ? Visibility.Collapsed : Visibility.Visible;

        LoadHeroImage();
        RefreshClock();
        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clockTimer.Tick += (_, _) => RefreshClock();
        _clockTimer.Start();
        Closed += (_, _) => _clockTimer.Stop();

        // รหัสฉุกเฉิน (WP3-4b, 2026-10-31) - poll เองทุก 5 วิ (loopback ไปที่ Agent บนเครื่องเดียวกัน
        // เบาพอที่จะ poll ถี่กว่า pipe push ของ Worker ได้โดยไม่กระทบอะไร) เพื่อ: (1) เปิด/ปิดลิงก์
        // "รหัสฉุกเฉิน" ตาม EmergencyCodeConfigured (2) โชว์/ซ่อนแบนเนอร์เด่นตอนติดต่อ Server ไม่ได้
        // เริ่มเรียกทันทีครั้งแรกด้วย (ไม่ต้องรอ 5 วิแรก) ไม่ใช้ _clockTimer เดิมเพราะ interval คนละ
        // ความหมายกัน (เวลาเปลี่ยนทุกวิ แต่ไม่จำเป็นต้องเช็ค connectivity ถี่ขนาดนั้น)
        _connectivityTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _connectivityTimer.Tick += async (_, _) => await RefreshEmergencyAndConnectivityStateAsync();
        _connectivityTimer.Start();
        Closed += (_, _) => _connectivityTimer.Stop();

        // P2-T2: แถบการเชื่อมต่อขอบล่าง (st-conn) + fade เข้า/ออก (Pilot 2 ข้อ 10)
        var connFeeder = new ConnectionBarFeeder(ConnBar, agentApiClient);
        Closed += (_, _) => connFeeder.Stop();
        OnionProcOparetor.UI.Services.WindowFade.Attach(this);
        _ = RefreshEmergencyAndConnectivityStateAsync();

#if DEBUG
        // --ui-preview=student-login + หนึ่งใน --login-error | --locked | --logged-in-elsewhere | --cannot-force |
        // --must-change-password (UI-6/UI-10) - จำลองสถานะของฟอร์มเพื่อถ่ายภาพ ไม่ต้องมี Agent/Server จริง
        var cmdArgs = Environment.GetCommandLineArgs();
        if (cmdArgs.Contains("--dark"))
        {
            // AgentTray ใช้ธีมสว่างตายตัว - สลับเป็นมืดเฉพาะตอนถ่ายภาพ เพื่อพิสูจน์ว่าฟอร์มใช้ซ้ำในธีมมืดได้
            // (Exam Shell/host อื่นอาจใช้ธีมมืด) ฟอร์มใช้ DynamicResource ล้วน จึงตามไปเอง
            foreach (var d in Application.Current.Resources.MergedDictionaries.ToList())
            {
                var src = d.Source?.OriginalString ?? string.Empty;
                if (src.EndsWith("Colors.Light.xaml") || src.EndsWith("Accent.Light.xaml"))
                {
                    d.Source = new Uri(src.Replace(".Light.", ".Dark."), UriKind.Absolute);
                }
            }
        }

        if (cmdArgs.Contains("--login-error"))
        {
            Form.ShowError("รหัสนักเรียนหรือรหัสผ่านไม่ถูกต้อง", attemptsLeft: cmdArgs.Contains("--with-attempts") ? 3 : null);
        }
        else if (cmdArgs.Contains("--not-found"))
        {
            Form.ShowError(StudentLoginForm.NotFoundMessage);
        }
        else if (cmdArgs.Contains("--locked"))
        {
            Form.ShowLocked();
        }
        else if (cmdArgs.Contains("--logged-in-elsewhere"))
        {
            Form.ShowLoggedInElsewhere("COM-12", canForce: true);
        }
        else if (cmdArgs.Contains("--cannot-force"))
        {
            Form.ShowLoggedInElsewhere("COM-12", canForce: false);
        }
        else if (cmdArgs.Contains("--must-change-password"))
        {
            Form.ShowMustChangePassword("สวัสดี สมชาย ใจดี · กรุณาตั้งรหัสผ่านใหม่ก่อนใช้งาน");
        }

        // วัด overflow จริง: panel ที่กำลังแสดงอยู่ใน Form สูงเกินพื้นที่ของ Form ไหม แล้ว log ลง TrayDiagnostics
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            try
            {
                var panel = LogicalTreeHelper.GetChildren((DependencyObject)Form.Content)
                    .OfType<FrameworkElement>().FirstOrDefault(c => c.Visibility == Visibility.Visible);
                if (panel is not null)
                {
                    var overflow = panel.ActualHeight - Form.ActualHeight;
                    TrayDiagnostics.Log(
                        $"UI10-OVERFLOW-CHECK state={Form.State} panel.ActualHeight={panel.ActualHeight:F1} "
                        + $"Form.ActualHeight={Form.ActualHeight:F1} overflow={overflow:F1} " + (overflow > 0 ? "CLIPPED" : "OK"));
                }
            }
            catch (Exception ex)
            {
                TrayDiagnostics.Log($"UI10-OVERFLOW-CHECK measurement failed: {ex.Message}");
            }
        });
#endif
    }

    /// <summary>
    /// ดึงสถานะ "ตั้งค่ารหัสฉุกเฉินไว้ไหม" + "ติดต่อ Server ได้ไหม" จาก Agent /status แล้วอัปเดต
    /// ลิงก์/แบนเนอร์ - คืนเงียบๆ ถ้า Agent local API ไม่ตอบ (คงค่าที่โชว์อยู่เดิมไว้ ไม่กระพริบ UI)
    /// </summary>
    private KeyLockHook? _keyLock;

    private void SyncKeyLock()
    {
        try
        {
            if (IsVisible)
            {
                if (_keyLock is null)
                {
                    var hook = new KeyLockHook();
                    if (hook.Install()) _keyLock = hook; else hook.Dispose();
                }
            }
            else
            {
                ReleaseKeyLock();
            }
        }
        catch (Exception ex)
        {
            TrayDiagnostics.Log($"[student-login] key lock sync failed: {ex.Message}");
            ReleaseKeyLock();
        }
    }

    private void ReleaseKeyLock()
    {
        var h = _keyLock;
        _keyLock = null;
        try { h?.Dispose(); } catch { /* ถอดไม่สำเร็จก็ไม่ให้ลาม */ }
    }

    private async Task RefreshEmergencyAndConnectivityStateAsync()
    {
        bool lastPollSucceeded;
        bool emergencyCodeConfigured;

        if (PreviewForceServerDown)
        {
            lastPollSucceeded = false;
            emergencyCodeConfigured = true;
        }
        else
        {
            var status = await _agentApiClient.GetStatusAsync();
            if (status is null)
            {
                return;
            }

            lastPollSucceeded = status.LastPollSucceeded;
            _machineName = status.MachineName;
            RefreshClock();
            emergencyCodeConfigured = status.EmergencyCodeConfigured;
        }

        _emergencyCodeConfigured = emergencyCodeConfigured;
        Form.EmergencyCodeAvailable = emergencyCodeConfigured;

        // แบนเนอร์เด่นตามที่ roadmap ระบุ ("จอฉุกเฉินควรขึ้นเมื่อติดต่อ Server ไม่ได้") - Form โชว์เฉพาะตอน
        // เครื่องนี้มีรหัสฉุกเฉินให้ใช้จริงเท่านั้น (ไม่มีประโยชน์ถ้าไม่ได้ตั้งค่าไว้)
        Form.ServerUnreachable = !lastPollSucceeded;
    }

    /// <summary>ก๊อปแนวทางเดียวกับ Console/MainWindow.xaml.cs LoadHeroImage - โหลดจากไฟล์ข้างแอปก่อน (ให้ครูเปลี่ยนภาพเองได้) fallback ไปภาพฝังในตัว exe ถ้าไม่มี/อ่านไม่ได้ ห้าม throw ขึ้นไปเด็ดขาด</summary>
    private void LoadHeroImage()
    {
        var externalPath = Path.Combine(AppContext.BaseDirectory, "Assets", "LoginHero.png");
        try
        {
            if (File.Exists(externalPath))
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.UriSource = new Uri(externalPath, UriKind.Absolute);
                bitmap.EndInit();
                HeroImage.Source = bitmap;
                return;
            }
        }
        catch (Exception ex)
        {
            TrayDiagnostics.Log($"[student-login] โหลด {externalPath} ไม่สำเร็จ ({ex.Message}) - ใช้ภาพที่ฝังไว้แทน");
        }

        try
        {
            HeroImage.Source = new BitmapImage(new Uri("pack://application:,,,/Assets/LoginHero.png"));
        }
        catch (Exception ex)
        {
            TrayDiagnostics.Log($"[student-login] โหลดภาพที่ฝังไว้ไม่สำเร็จด้วย ({ex.Message}) - ไม่มีภาพแสดง แต่ไม่ crash");
        }
    }

    // wireframe: "COM-25 · พุธ 29 ต.ค. 2569 · 10:31" - ชื่อเครื่องมาจาก Agent /status (ยังไม่รู้ = ไม่โชว์)
    private string? _machineName;

    private void RefreshClock() =>
        ClockText.Text = (string.IsNullOrWhiteSpace(_machineName) ? string.Empty : _machineName + " · ")
                         + OnionProcOparetor.UI.Services.ThaiTime.Format(DateTime.Now);

    private async void Form_LoginRequested(string identifier, string password) =>
        await SubmitLoginAsync(identifier, password, force: false);

    // ยืนยัน "ใช้ที่เครื่องนี้แทน" - ส่ง login ซ้ำด้วยข้อมูลที่กรอกไว้เดิม (เก็บไว้ในหน่วยความจำชั่วคราวเท่านั้น)
    private async void Form_ForceLoginRequested() =>
        await SubmitLoginAsync(_lastIdentifier, _lastPassword, force: true);

    private string _lastIdentifier = string.Empty;
    private string _lastPassword = string.Empty;

    private async System.Threading.Tasks.Task SubmitLoginAsync(string identifier, string password, bool force)
    {
        if (string.IsNullOrEmpty(identifier) || string.IsNullOrEmpty(password))
        {
            Form.ShowError("กรุณากรอกเมลโรงเรียน/รหัสนักเรียน และรหัสผ่าน");
            return;
        }

        _lastIdentifier = identifier;
        _lastPassword = password;
        Form.IsBusy = true;

        var status = await _agentApiClient.GetStatusAsync();
        if (status is null || string.IsNullOrWhiteSpace(status.ClientGuid))
        {
            Form.IsBusy = false;
            Form.ShowError("ติดต่อ Agent บนเครื่องนี้ไม่ได้ - ลองใหม่อีกครั้ง");
            return;
        }

        var result = await _studentApiClient.LoginAsync(status.ClientGuid, status.MachineName, identifier, password, force);
        Form.IsBusy = false;

        if (result is null)
        {
            Form.ShowError("ติดต่อ Server ไม่ได้ - เช็คว่า Server เปิดอยู่");
            return;
        }

        // เก็บรหัสผ่านไว้เฉพาะตอนที่ผู้ใช้อาจกด "ใช้ที่เครื่องนี้แทน" ต่อ (LoggedInElsewhere) นอกนั้นล้างทิ้งทันที
        if (result.Status != "LoggedInElsewhere")
        {
            _lastPassword = string.Empty;
        }

        switch (result.Status)
        {
            case "Success":
                await CompleteLoginAsync(result.Student, result.SessionId);
                break;

            case "MustChangePassword":
                _pendingToken = result.PendingToken;
                Form.ShowMustChangePassword(
                    string.IsNullOrWhiteSpace(result.FullName)
                        ? "กรุณาตั้งรหัสผ่านใหม่ก่อนใช้งาน"
                        : $"สวัสดี {result.FullName} · กรุณาตั้งรหัสผ่านใหม่ก่อนใช้งาน",
                    result.PasswordMinLength > 0 ? result.PasswordMinLength : 6);
                break;

            case "LoggedInElsewhere":
                Form.ShowLoggedInElsewhere(result.OtherMachineName, result.CanForce);
                break;

            case "Locked":
                Form.ShowLocked();
                break;

            default:
                // "InvalidCredentials" และกรณีไม่รู้จักอื่นๆ - ไม่บอกว่าผิดช่องไหน (ดู wireframe st-login-states #1)
                Form.ShowError(result.Reason == "not_found" ? StudentLoginForm.NotFoundMessage : "รหัสนักเรียนหรือรหัสผ่านไม่ถูกต้อง");
                break;
        }
    }

    private async void Form_SavePasswordRequested(string newPassword, string confirmPassword)
    {
        if (string.IsNullOrEmpty(_pendingToken))
        {
            Form.ShowError("ลิงก์เปลี่ยนรหัสผ่านหมดอายุ - กรุณาล็อกอินใหม่");
            return;
        }

        if (newPassword != confirmPassword)
        {
            Form.ShowChangePasswordError("รหัสผ่านใหม่ทั้งสองช่องไม่ตรงกัน");
            return;
        }

        Form.IsBusy = true;
        var result = await _studentApiClient.ChangePasswordAsync(_pendingToken, newPassword, confirmPassword);
        Form.IsBusy = false;

        if (result is null)
        {
            Form.ShowChangePasswordError("ติดต่อ Server ไม่ได้ - เช็คว่า Server เปิดอยู่");
            return;
        }

        if (result.Status == "Success")
        {
            await CompleteLoginAsync(result.Student, result.SessionId);
            return;
        }

        Form.ShowChangePasswordError(result.Error ?? "ตั้งรหัสผ่านใหม่ไม่สำเร็จ");
    }

    private async System.Threading.Tasks.Task CompleteLoginAsync(StudentDto? student, int? sessionId)
    {
        if (student is null)
        {
            Form.ShowError("ล็อกอินสำเร็จแต่ไม่ได้ข้อมูลนักเรียนกลับมา - กรุณาลองใหม่");
            return;
        }

        await _agentApiClient.NotifyStudentSessionAsync(true, student.StudentCode, student.FullName);
        LoginSucceeded?.Invoke(student, sessionId);
        ForceClose();
    }

    private void Form_StaffSessionRequested() => StaffSessionRequested?.Invoke();

    // ทั้งลิงก์เล็กๆ และปุ่มในแบนเนอร์เด่นของฟอร์มยิง event ตัวเดียวกันนี้
    private void Form_EmergencyCodeRequested() => OpenEmergencyWindow();

    /// <summary>
    /// เปิด EmergencyWindow ซ้อนทับจอล็อกอินนักเรียน (WP3-4b, 2026-10-31) - ทั้งจากลิงก์เล็กๆ และจาก
    /// ปุ่มในแบนเนอร์เด่นเรียกตัวนี้ตัวเดียวกัน ไม่ทำอะไรถ้ายังไม่ได้ตั้งค่า secret ไว้ (ลิงก์ถูกปิดอยู่แล้ว
    /// ตาม ApplyEmergencyCodeAvailability แต่เช็คซ้ำอีกชั้นกันกด race กับตอนกำลัง refresh สถานะอยู่พอดี)
    /// </summary>
    private void OpenEmergencyWindow()
    {
        if (!_emergencyCodeConfigured)
        {
            return;
        }

        var window = new EmergencyWindow(_agentApiClient) { Owner = this };
        window.UnlockSucceeded += () => Dispatcher.BeginInvoke(() => EmergencyUnlockSucceeded?.Invoke());
        window.Show();
    }

    private static void ConfirmThenRunShutdown(string action, string verb)
    {
        var confirmed = MessageBox.Show(
            $"ต้องการ{action}เครื่องนี้ใช่หรือไม่?",
            $"ยืนยันการ{action}เครื่อง",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

        if (!confirmed)
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("shutdown", verb) { CreateNoWindow = true, UseShellExecute = false });
        }
        catch (Exception ex)
        {
            TrayDiagnostics.Log($"[student-login] เรียก shutdown.exe ไม่สำเร็จ: {ex.Message}");
        }
    }

    private void ShutdownButton_Click(object sender, RoutedEventArgs e) => ConfirmThenRunShutdown("ปิด", "/s /t 0");

    private void RestartButton_Click(object sender, RoutedEventArgs e) => ConfirmThenRunShutdown("รีสตาร์ท", "/r /t 0");

    /// <summary>เรียกจาก App.xaml.cs เท่านั้น (login สำเร็จแล้ว หรือ Agent แจ้งว่าไม่ต้องบังคับ login แล้ว) - ทางเดียวที่ปิดหน้าต่างนี้ได้จริง (เหมือน LockScreenWindow)</summary>
    public void ForceClose()
    {
        _allowClose = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            // soft gate ระดับแอป (ดู doc comment บน .xaml) - กัน Alt+F4/การปิดอื่นๆ ที่ไม่ได้มาจาก
            // ForceClose() นักเรียนต้อง login หรือรอ Agent บอกว่าไม่บังคับแล้วเท่านั้นถึงปิดได้
            e.Cancel = true;
            return;
        }

        base.OnClosing(e);
    }
}
