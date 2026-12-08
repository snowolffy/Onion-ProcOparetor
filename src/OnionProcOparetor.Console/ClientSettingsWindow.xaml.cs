using System.Windows;
using System.Windows.Controls;
using OnionProcOparetor.Console.Models;
using OnionProcOparetor.Console.Services;

namespace OnionProcOparetor.Console;

/// <summary>
/// UI-3c (2026-11-03): migrate จาก Window (ShowDialog) เป็น UserControl ตามแบบแผน UI-3a - ไม่ปิดตัวเอง
/// ตรงๆ อีกต่อไป แค่ raise <see cref="ResultChosen"/> (true = บันทึกสำเร็จ, false = ยกเลิก/Esc) ให้
/// caller ปิด host ของตัวเอง (SidePanelHost หรือ DialogHost ขึ้นกับว่าเปิดจากไหน - ดู
/// DashboardWindow.InspectorClientSettingsButton_Click กับ ActionPanelWindow.SettingsButton_Click)
/// </summary>
public partial class ClientSettingsWindow : UserControl
{
    private readonly ApiClient _apiClient;
    private readonly ClientMachineDto _client;

    /// <summary>true = บันทึกสำเร็จ, false = ยกเลิก</summary>
    public event System.Action<bool>? ResultChosen;

    public ClientSettingsWindow(ApiClient apiClient, ClientMachineDto client)
    {
        InitializeComponent();
        _apiClient = apiClient;
        _client = client;

        Shell.Title = "ตั้งค่าเฉพาะเครื่อง";
        Shell.Subtitle = client.MachineName;
        PollIntervalOverrideBox.Text = client.PollIntervalOverrideSeconds?.ToString() ?? "";
    }

    private async void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        var input = PollIntervalOverrideBox.Text.Trim();
        int? overrideSeconds;

        if (string.IsNullOrEmpty(input))
        {
            overrideSeconds = null;
        }
        else if (int.TryParse(input, out var parsed) && parsed > 0)
        {
            overrideSeconds = parsed;
        }
        else
        {
            StatusText.Text = "กรุณากรอกตัวเลขจำนวนเต็มบวก หรือเว้นว่างไว้เพื่อใช้ค่า default";
            // SetResourceReference ไม่ใช่ FindResource: FindResource คืน "ค่า ณ ตอนนั้น" ครั้งเดียว ซึ่งจะค้างอยู่กับธีมเดิมตลอดไปเมื่อผู้ใช้สลับธีม - SetResourceReference ผูกเป็น DynamicResource จริงเหมือนที่เขียนใน XAML จึงตามธีมใหม่ให้เอง
            StatusText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "Brush.Danger.Default");
            return;
        }

        await ApplySettingAsync(overrideSeconds);
    }

    private async void ClearOverrideButton_Click(object sender, RoutedEventArgs e)
    {
        PollIntervalOverrideBox.Text = "";
        await ApplySettingAsync(null);
    }

    /// <summary>
    /// ทางหลัก: push ผ่าน SendCommandAsync (SignalR) ทันที ให้ Agent ที่ connected อยู่ตอนนี้ apply
    /// effect ทันทีไม่ต้องรอ poll รอบถัดไป (ดู CommandProcessor.HandleUpdateSettingsAsync ฝั่ง Agent)
    /// ถือว่า "ส่งสำเร็จ" คือจบ ไม่รอ ack กลับมาก่อนถึงจะอัปเดต UI - เขียนลง DB (ที่มาของ poll
    /// safety-net เดิม) แบบ fire-and-forget คู่ขนานไปด้วยเพื่อให้ค่าที่แสดงผล/poll สอดคล้องกัน
    ///
    /// ถ้า SendCommandAsync ล้มเหลวจริงๆ (เช่น server ต่อไม่ได้เลย) ค่อย fallback ไปรอผลของการเขียน
    /// DB ตรงแทน (ทางเดียวที่เหลือให้ persist ได้ตอนนี้)
    /// </summary>
    private async Task ApplySettingAsync(int? overrideSeconds)
    {
        StatusText.Text = "กำลังส่งคำสั่ง...";
        StatusText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "Brush.Status.Offline");

        var payload = new { pollIntervalOverrideSeconds = overrideSeconds };
        var commandSent = await _apiClient.SendCommandAsync(_client.ClientGuid, "UpdateSettings", payload);

        if (commandSent)
        {
            _ = _apiClient.UpdateClientSettingsAsync(_client.Id, overrideSeconds);
            ResultChosen?.Invoke(true);
            return;
        }

        var dbSuccess = await _apiClient.UpdateClientSettingsAsync(_client.Id, overrideSeconds);
        if (dbSuccess)
        {
            ResultChosen?.Invoke(true);
        }
        else
        {
            StatusText.Text = "บันทึกไม่สำเร็จ ลองใหม่อีกครั้ง";
            StatusText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "Brush.Danger.Default");
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e) => ResultChosen?.Invoke(false);
}
