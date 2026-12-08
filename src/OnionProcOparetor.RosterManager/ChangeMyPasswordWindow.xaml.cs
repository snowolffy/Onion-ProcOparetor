using System.Windows;
using OnionProcOparetor.RosterManager.Services;

namespace OnionProcOparetor.RosterManager;

public partial class ChangeMyPasswordWindow : Window
{
    private readonly ApiClient _apiClient;
    private readonly bool _forced;

    /// <param name="forced">true = บังคับเปลี่ยนจากรหัสเริ่มต้นตอนล็อกอิน (เสร็จแล้วเปิด Roster) · false = เปลี่ยนเองจากเมนูเครื่องมือ</param>
    public ChangeMyPasswordWindow(ApiClient apiClient, bool forced = true)
    {
        InitializeComponent();
        _apiClient = apiClient;
        _forced = forced;

        if (forced)
        {
            Shell.Title = "ต้องเปลี่ยนรหัสผ่านก่อนใช้งาน";
            IntroText.Text = "บัญชีนี้ยังใช้รหัสผ่านเริ่มต้นอยู่ กรุณาตั้งรหัสผ่านใหม่ก่อนเข้าใช้ Roster Manager";
            OldPanel.Visibility = Visibility.Collapsed;
            SaveButton.Content = "บันทึกและเข้าใช้งาน";
            CancelButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            Title = "เปลี่ยนรหัสผ่านของฉัน";
            Shell.Title = "เปลี่ยนรหัสผ่านของฉัน";
            IntroText.Visibility = Visibility.Collapsed;
            ConfirmPanel.Visibility = Visibility.Collapsed;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
    }

    private void Fail(string message)
    {
        StatusText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "Brush.Danger.Default");
        StatusText.Text = message;
    }

    private async void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        var newPassword = NewPasswordBox.Password;

        if (newPassword.Length < 8)
        {
            Fail("รหัสผ่านใหม่ต้องมีอย่างน้อย 8 ตัว");
            return;
        }

        if (_forced && newPassword != ConfirmPasswordBox.Password)
        {
            Fail("รหัสผ่านทั้งสองช่องไม่ตรงกัน");
            return;
        }

        SaveButton.IsEnabled = false;

        if (!_forced && !await _apiClient.VerifyPasswordAsync(OldPasswordBox.Password))
        {
            Fail("รหัสผ่านเดิมไม่ถูกต้อง");
            SaveButton.IsEnabled = true;
            return;
        }

        var (success, message) = await _apiClient.ChangeMyPasswordAsync(newPassword);

        if (success)
        {
            ToastService.Success("เปลี่ยนรหัสผ่านสำเร็จ");
            if (_forced)
            {
                var roster = new RosterWindow(_apiClient);
                roster.Show();
                Close();
            }
            else
            {
                DialogResult = true;
                Close();
            }
        }
        else
        {
            Fail(message);
            SaveButton.IsEnabled = true;
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
