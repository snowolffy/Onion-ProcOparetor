using System.Windows;
using System.Windows.Controls;
using OnionProcOparetor.Console.Services;

namespace OnionProcOparetor.Console;

/// <summary>M0-2: dialog ล็อกอินใหม่เมื่อเซสชันหมดอายุ (ดู MainWindow.ShowSessionExpiredAsync)
/// ResultChosen: true = ล็อกอินใหม่สำเร็จ (ApiClient ตัวเดิมได้ token ใหม่), false = กด "เข้าด้วยบัญชีอื่น"</summary>
public partial class SessionExpiredDialog : UserControl
{
    private readonly ApiClient _apiClient;

    public event System.Action<bool>? ResultChosen;

    public SessionExpiredDialog(ApiClient apiClient)
    {
        InitializeComponent();
        _apiClient = apiClient;
        UsernameBox.Text = apiClient.Username ?? string.Empty;
        Loaded += (_, _) => PasswordBox.Focus();
    }

    private async void LoginButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(PasswordBox.Password))
        {
            ShowError("กรุณากรอกรหัสผ่าน");
            return;
        }

        LoginButton.IsEnabled = false;
        StatusText.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Status.Offline");
        StatusText.Text = "กำลังเข้าสู่ระบบ...";

        var (success, message) = await _apiClient.LoginAsync(UsernameBox.Text, PasswordBox.Password);
        if (success)
        {
            ResultChosen?.Invoke(true);
            return;
        }

        PasswordBox.Clear();
        PasswordBox.Focus();
        ShowError(message);
        LoginButton.IsEnabled = true;
    }

    private void OtherAccountButton_Click(object sender, RoutedEventArgs e) => ResultChosen?.Invoke(false);

    private void ShowError(string text)
    {
        StatusText.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Danger.Default");
        StatusText.Text = text;
    }
}
