using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using OnionProcOparetor.RosterManager.Models;
using OnionProcOparetor.RosterManager.Services;

namespace OnionProcOparetor.RosterManager;

public partial class LoginWindow : Window
{
    private ApiClient _apiClient = new();

    public LoginWindow()
    {
        InitializeComponent();

        var connection = SettingsService.Current.Connection;
        ServerIpBox.Text = connection.ServerHost;
        PortBox.Text = connection.ServerPort;
        UseHttpsCheckBox.IsChecked = connection.UseHttps;
        UsernameBox.Text = connection.Username;
        RefreshServerSummary();
        // ยังไม่เคยเชื่อมต่อ (ไม่มีชื่อผู้ใช้ที่จำไว้) = กางช่อง Server ให้กรอกเลย
        if (string.IsNullOrEmpty(connection.Username)) ChangeServerButton_Click(this, new RoutedEventArgs());

        LoadHeroImage();
    }

    /// <summary>ภาพฝั่งซ้ายของการ์ด - ลองโหลดจากไฟล์ "ข้างแอป" ก่อน ถ้าไม่มีให้ fallback ไปใช้ภาพที่
    /// ฝังในตัว exe เอง (pack resource) - pattern เดียวกับ Console/MainWindow.xaml.cs LoadHeroImage
    /// ต้องไม่ throw ขึ้นไปเด็ดขาด (ลบไฟล์ภาพทิ้งแล้วแอปต้องไม่ crash)</summary>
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
            RosterDiagnostics.WriteLine($"LoginWindow: โหลด {externalPath} ไม่สำเร็จ ({ex.Message}) - ใช้ภาพที่ฝังไว้แทน");
        }

        HeroImage.Source = new BitmapImage(new Uri("pack://application:,,,/Assets/LoginHero.png"));
    }

    private void RefreshServerSummary()
    {
        var port = PortBox.Text.Trim();
        ServerSummaryText.Text = $"Server  {ServerIpBox.Text.Trim()}{(port.Length > 0 ? ":" + port : "")}{(UseHttpsCheckBox.IsChecked == true ? " · HTTPS" : "")}";
    }

    private void ChangeServerButton_Click(object sender, RoutedEventArgs e)
    {
        ServerSummaryRow.Visibility = Visibility.Collapsed;
        ServerEditPanel.Visibility = Visibility.Visible;
    }

    private async void ConnectButton_Click(object sender, RoutedEventArgs e)
    {
        var serverIp = ServerIpBox.Text.Trim();
        var port = PortBox.Text.Trim();
        var username = UsernameBox.Text.Trim();
        var password = PasswordBox.Password;
        var useHttps = UseHttpsCheckBox.IsChecked == true;

        if (string.IsNullOrEmpty(serverIp) || string.IsNullOrEmpty(username))
        {
            StatusText.Text = "กรุณากรอก Server IP และ Username";
            return;
        }

        // ปล่อยช่องพอร์ตว่าง = ใช้พอร์ตมาตรฐานของ Server (8787) · ค่าเริ่มต้นของช่องว่างแล้ว (P2-F2) จึงต้องมี fallback ตรงนี้
        if (string.IsNullOrEmpty(port)) port = "8787";
        var serverAddress = $"{serverIp}:{port}";

        ConnectButton.IsEnabled = false;
        StatusText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "Brush.Status.Offline");
        StatusText.Text = "กำลังเชื่อมต่อ...";

        _apiClient = new ApiClient();
        _apiClient.SetServer(serverAddress, useHttps);
        var (success, message) = await _apiClient.LoginAsync(username, password);

        if (success)
        {
            SaveConnectionAsDefault(serverIp, port, useHttps, username);

            if (_apiClient.HasDefaultPassword)
            {
                StatusText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "Brush.Status.Online");
                StatusText.Text = "เชื่อมต่อสำเร็จ กรุณาเปลี่ยน password ก่อนใช้งาน...";

                var changeWindow = new ChangeMyPasswordWindow(_apiClient);
                changeWindow.Show();
                Close();
                return;
            }

            StatusText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "Brush.Status.Online");
            StatusText.Text = "เชื่อมต่อสำเร็จ กำลังเปิด Roster Manager...";

            ToastService.Success($"เข้าสู่ระบบสำเร็จ ({username})");

            var roster = new RosterWindow(_apiClient);
            roster.Show();
            Close();
        }
        else
        {
            StatusText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "Brush.Danger.Default");
            // Server ใหม่ที่ยังไม่มีบัญชีเลย: บอกทางแทนที่จะให้ดูเหมือนรหัสผ่านผิด (ตั้งค่าครั้งแรกทำที่ Console - P2-C4)
            StatusText.Text = await _apiClient.IsSetupNeededAsync()
                ? "Server นี้ยังไม่มีบัญชีผู้ดูแล · เปิด Console เพื่อตั้งค่าครั้งแรกก่อน แล้วค่อยกลับมาเข้าสู่ระบบที่นี่"
                : message;
            ConnectButton.IsEnabled = true;
        }
    }

    private static void SaveConnectionAsDefault(string serverHost, string serverPort, bool useHttps, string username)
    {
        var current = SettingsService.Current;
        var updated = new RosterSettings
        {
            Theme = current.Theme,
            Connection = new RosterConnectionSettings
            {
                ServerHost = serverHost,
                ServerPort = string.IsNullOrEmpty(serverPort) ? current.Connection.ServerPort : serverPort,
                UseHttps = useHttps,
                Username = username
            }
        };

        SettingsService.Save(updated);
    }
}
