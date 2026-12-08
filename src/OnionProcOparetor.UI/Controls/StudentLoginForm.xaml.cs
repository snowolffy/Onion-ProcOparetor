using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace OnionProcOparetor.UI.Controls;

/// <summary>สถานะที่ฟอร์มกำลังแสดง (ตรงกับ st-login-states: 1 รหัสผิดคือ Login + ข้อความ error)</summary>
public enum StudentLoginFormState
{
    Login,
    Locked,
    LoggedInElsewhere,
    MustChangePassword
}

/// <summary>
/// ช่องล็อกอินนักเรียนใช้ซ้ำได้ (UI-10) - รหัสนักเรียน/เมล + รหัสผ่าน + ข้อความ error ครบทุกสถานะ
/// ไม่รู้จัก Server/Agent: host (StudentLoginWindow ของ AgentTray, Exam Shell ฯลฯ) ฟัง event ด้านล่าง
/// เรียก API เองแล้วสั่ง ShowXxx() กลับมา
///
/// วิธีใช้ใน host:
///   &lt;ui:StudentLoginForm x:Name="Form" LoginRequested="..." ForceLoginRequested="..." .../&gt;
///   ตอบ "รหัสผิด" -> Form.ShowError("รหัสนักเรียนหรือรหัสผ่านไม่ถูกต้อง")
///   ตอบ "Locked" -> Form.ShowLocked() · "LoggedInElsewhere" -> Form.ShowLoggedInElsewhere(machine, canForce)
///   ตอบ "MustChangePassword" -> Form.ShowMustChangePassword(greeting, minLength)
///   ระหว่างรอ API -> Form.IsBusy = true
/// </summary>
public partial class StudentLoginForm : UserControl
{
    /// <summary>หัวข้อของสถานะ Login (ค่าเริ่มต้น "เข้าสู่ระบบเพื่อใช้งานเครื่อง") - Exam Shell ตั้งเป็น "เข้าสู่ระบบเพื่อเข้าสอบ"</summary>
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(StudentLoginForm), new PropertyMetadata("เข้าสู่ระบบเพื่อใช้งานเครื่อง"));

    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }

    /// <summary>ข้อความเมื่อ Server ตอบ reason = not_found (P3-C1)</summary>
    public const string NotFoundMessage = "ไม่พบรหัสนักเรียนนี้ในระบบ";

    public StudentLoginForm()
    {
        InitializeComponent();
        EmergencyCodeAvailable = false;
    }

    // ---------------- events ออกไปหา host ----------------

    /// <summary>กดเข้าสู่ระบบ/Enter ที่ช่องรหัสผ่าน (identifier, password) - ช่องว่างตรวจโดย host (หรือเรียก ShowError เอง)</summary>
    public event Action<string, string>? LoginRequested;

    /// <summary>กด "ใช้ที่เครื่องนี้แทน" (ยืนยันเตะเครื่องเดิม) - host ส่ง login ซ้ำด้วย force=true</summary>
    public event Action? ForceLoginRequested;

    /// <summary>กด "บันทึกแล้วเข้าใช้งาน" (รหัสใหม่, ยืนยันรหัสใหม่)</summary>
    public event Action<string, string>? SavePasswordRequested;

    /// <summary>กดลิงก์ "สำหรับครู: Staff session"</summary>
    public event Action? StaffSessionRequested;

    /// <summary>กดลิงก์/ปุ่ม "รหัสฉุกเฉิน" (ยิงเฉพาะตอน EmergencyCodeAvailable = true)</summary>
    public event Action? EmergencyCodeRequested;

    // ---------------- state ----------------

    public StudentLoginFormState State { get; private set; } = StudentLoginFormState.Login;

    /// <summary>เปิด/ปิดปุ่มทุกปุ่มระหว่างรอ API กันกดซ้ำ</summary>
    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            _isBusy = value;
            LoginButton.IsEnabled = !value;
            ForceLoginButton.IsEnabled = !value;
            SavePasswordButton.IsEnabled = !value;
        }
    }
    private bool _isBusy;

    public string Identifier => IdentifierBox.Text.Trim();
    public string Password => PasswordBox.Password;

    /// <summary>ซ่อนลิงก์ Staff session (เช่นใน Exam Shell ไม่ต้องมี)</summary>
    public bool ShowStaffSessionLink
    {
        get => StaffSessionLink.Visibility == Visibility.Visible;
        set
        {
            StaffSessionLink.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            UpdateFooterVisibility();
        }
    }

    /// <summary>ซ่อนลิงก์รหัสฉุกเฉินทั้งอัน (host ที่ไม่มีแนวคิดนี้ตั้ง false)</summary>
    public bool ShowEmergencyLink
    {
        get => EmergencyLink.Visibility == Visibility.Visible;
        set
        {
            EmergencyLink.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            UpdateFooterVisibility();
        }
    }

    /// <summary>true = ตั้งรหัสฉุกเฉินไว้แล้ว ลิงก์กดได้ · false = แสดงเป็นข้อความเทา "(ยังไม่พร้อมใช้งาน)"</summary>
    public bool EmergencyCodeAvailable
    {
        get => _emergencyAvailable;
        set
        {
            _emergencyAvailable = value;
            EmergencyLink.Text = value ? "รหัสฉุกเฉิน (เมื่อ Server ล่ม)" : "รหัสฉุกเฉิน (ยังไม่พร้อมใช้งาน)";
            EmergencyLink.Cursor = value ? Cursors.Hand : Cursors.Arrow;
            EmergencyLink.TextDecorations = value ? TextDecorations.Underline : null;
            EmergencyLink.SetResourceReference(TextBlock.ForegroundProperty,
                value ? "Brush.Accent.Dark" : "Brush.Text.Secondary");
            UpdateBanner();
        }
    }
    private bool _emergencyAvailable;

    /// <summary>true = ติดต่อ Server ไม่ได้ - โชว์แบนเนอร์เด่น (เฉพาะเมื่อ EmergencyCodeAvailable ด้วย)</summary>
    public bool ServerUnreachable
    {
        get => _serverUnreachable;
        set
        {
            _serverUnreachable = value;
            UpdateBanner();
        }
    }
    private bool _serverUnreachable;

    private void UpdateBanner()
    {
        var show = _serverUnreachable && _emergencyAvailable;
        ServerUnreachableBanner.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        // แบนเนอร์กินที่แนวตั้งมาก - การ์ดเตี้ย (645x360) จึงซ่อนบรรทัด "ลืมรหัสผ่าน" ชั่วคราวตอนมีแบนเนอร์ กันล้น
        ForgotHint.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateFooterVisibility() =>
        FooterLinks.Visibility = (StaffSessionLink.Visibility == Visibility.Visible
                                  || EmergencyLink.Visibility == Visibility.Visible)
            ? Visibility.Visible
            : Visibility.Collapsed;

    // ---------------- API ให้ host สั่งสลับสถานะ ----------------

    /// <summary>กลับหน้าล็อกอินปกติ (ล้างข้อความ error + ล้างช่องรหัสผ่านเสมอ เพื่อความปลอดภัย)</summary>
    public void ShowLogin()
    {
        LoginErrorBanner.Visibility = Visibility.Collapsed;
        PasswordBox.Clear();
        SetPasswordInvalid(false);
        SwitchTo(StudentLoginFormState.Login);
    }

    /// <summary>
    /// หน้าล็อกอิน + กล่องแดง (wireframe #1) - ไม่บอกว่าผิดช่องไหน · attemptsLeft ถ้ารู้ จะต่อท้าย
    /// "· ลองได้อีก N ครั้ง" (Server ยังไม่ส่งค่านี้มา = ส่ง null แล้วข้ามไป)
    /// </summary>
    public void ShowError(string message, int? attemptsLeft = null)
    {
        SwitchTo(StudentLoginFormState.Login);
        LoginErrorText.Text = attemptsLeft is int n && n > 0 ? $"{message} · ลองได้อีก {n} ครั้ง" : message;
        LoginErrorBanner.Visibility = Visibility.Visible;
        PasswordBox.Clear();
        SetPasswordInvalid(true);
    }

    /// <summary>บัญชีถูกล็อก (wireframe #2)</summary>
    public void ShowLocked() => SwitchTo(StudentLoginFormState.Locked);

    /// <summary>บัญชีใช้อยู่ที่เครื่องอื่น (wireframe #3) - canForce=false จะเหลือแค่ปุ่มยกเลิก</summary>
    public void ShowLoggedInElsewhere(string? otherMachineName, bool canForce)
    {
        ElsewhereTitleText.Text = $"บัญชีนี้กำลังใช้อยู่ที่ {otherMachineName}";
        ElsewhereDetailText.Text = canForce
            ? $"ถ้าดำเนินการต่อ เครื่อง {otherMachineName} จะถูกออกจากระบบทันที"
            : "ไม่สามารถเข้าใช้งานเครื่องนี้ได้ กรุณาออกจากระบบที่เครื่องนั้นก่อน";
        ForceLoginButton.Visibility = canForce ? Visibility.Visible : Visibility.Collapsed;
        SwitchTo(StudentLoginFormState.LoggedInElsewhere);
    }

    /// <summary>ต้องตั้งรหัสใหม่ (wireframe #4) - greeting เช่น "สวัสดี สมชาย · กรุณาตั้งรหัสผ่านใหม่ก่อนใช้งาน"</summary>
    public void ShowMustChangePassword(string greeting, int minLength = 6)
    {
        MustChangeGreetingText.Text = greeting;
        NewPasswordLabel.Text = $"รหัสผ่านใหม่ (อย่างน้อย {minLength} ตัว)";
        NewPasswordBox.Clear();
        ConfirmPasswordBox.Clear();
        ChangePasswordErrorText.Visibility = Visibility.Collapsed;
        SwitchTo(StudentLoginFormState.MustChangePassword);
    }

    public void ShowChangePasswordError(string message)
    {
        ChangePasswordErrorText.Text = message;
        ChangePasswordErrorText.Visibility = Visibility.Visible;
    }

    /// <summary>ล้างทุกช่องกลับสภาพเริ่มต้น (host เรียกเมื่อจอกลับมาแสดงใหม่)</summary>
    public void Reset()
    {
        IdentifierBox.Clear();
        NewPasswordBox.Clear();
        ConfirmPasswordBox.Clear();
        ShowLogin();
    }

    private void SwitchTo(StudentLoginFormState state)
    {
        State = state;
        LoginPanel.Visibility = state == StudentLoginFormState.Login ? Visibility.Visible : Visibility.Collapsed;
        LockedPanel.Visibility = state == StudentLoginFormState.Locked ? Visibility.Visible : Visibility.Collapsed;
        LoggedInElsewherePanel.Visibility = state == StudentLoginFormState.LoggedInElsewhere ? Visibility.Visible : Visibility.Collapsed;
        MustChangePasswordPanel.Visibility = state == StudentLoginFormState.MustChangePassword ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>ช่องรหัสผ่านขอบแดงหนา 2 ตอนรหัสผิด (wireframe #1 .in-err)</summary>
    private void SetPasswordInvalid(bool invalid)
    {
        if (invalid)
        {
            PasswordBox.SetResourceReference(Control.BorderBrushProperty, "Brush.Danger.Default");
            PasswordBox.BorderThickness = new Thickness(2);
        }
        else
        {
            PasswordBox.ClearValue(Control.BorderBrushProperty);
            PasswordBox.ClearValue(Control.BorderThicknessProperty);
        }
    }

    // ---------------- handlers ----------------

    private void IdentifierBox_TextChanged(object sender, TextChangedEventArgs e) =>
        IdentifierPlaceholder.Visibility = IdentifierBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void PasswordBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            LoginButton_Click(sender, e);
        }
    }

    private void ConfirmPasswordBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            SavePasswordButton_Click(sender, e);
        }
    }

    private void LoginButton_Click(object sender, RoutedEventArgs e) => LoginRequested?.Invoke(Identifier, Password);

    private void ForceLoginButton_Click(object sender, RoutedEventArgs e) => ForceLoginRequested?.Invoke();

    private void SavePasswordButton_Click(object sender, RoutedEventArgs e) =>
        SavePasswordRequested?.Invoke(NewPasswordBox.Password, ConfirmPasswordBox.Password);

    private void BackToLoginButton_Click(object sender, RoutedEventArgs e) => ShowLogin();

    private void StaffSessionLink_Click(object sender, MouseButtonEventArgs e) => StaffSessionRequested?.Invoke();

    private void EmergencyLink_Click(object sender, MouseButtonEventArgs e)
    {
        if (_emergencyAvailable)
        {
            EmergencyCodeRequested?.Invoke();
        }
    }

}
