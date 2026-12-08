using System;
using System.Windows;
using System.Windows.Controls;
using OnionProcOparetor.Console.Models;
using OnionProcOparetor.Console.Services;

namespace OnionProcOparetor.Console;

/// <summary>ผลลัพธ์ของการกด "เริ่มส่งจอ" สำเร็จ - DashboardWindow ใช้เปิด BroadcastWarningBarWindow ต่อ (ดู ScreenBroadcastButton_Click)</summary>
public sealed class ScreenBroadcastSession
{
    public required List<ClientMachineDto> Targets { get; init; }
    public required string ViewerMode { get; init; }
    public required string? TeacherDisplayName { get; init; }
    public int SuccessCount { get; init; }
    public int FailCount { get; init; }

    /// <summary>UI-9 (2026-11-04): ชื่อห้องที่ส่งไป (null = ส่งแบบ "เครื่องที่เลือกไว้" ไม่ใช่ทั้งห้อง) - ใช้แสดงในแถบ "กำลังส่งจอ · ห้อง · N เครื่อง" ตอนหุบ</summary>
    public string? RoomName { get; init; }
}

/// <summary>
/// "ส่งจอครู" (WP4-4, 2026-11-01) - ขั้นตอน 1 (ตั้งค่าก่อนเริ่ม) ดู wireframe tc-broadcast.dc.html
/// เปิดจากปุ่มบนแถบคำสั่งของ Clients (ดู DashboardWindow.ScreenBroadcastButton_Click)
///
/// ตั้งใจให้หน้าต่างนี้ "เรียก API เอง" เหมือน ExamModeWindow (ไม่ใช่แค่เก็บ input แล้วให้ผู้เรียกไปสั่งต่อ
/// แบบ OpenUrlWindow) เพราะต้องรอผล "ส่ง command ถึงกี่เครื่อง" ก่อนตัดสินใจว่าจะเปิดแถบแดง (ขั้นตอน 2)
/// ต่อไหม - ถ้าส่งไม่ถึงเครื่องไหนเลยก็ไม่ควรเริ่ม capture หน้าจอเปล่าๆ
/// </summary>
public partial class ScreenBroadcastSetupWindow : UserControl
{
    /// <summary>UI-3b (2026-11-03): true = เริ่มส่งจอสำเร็จอย่างน้อย 1 เครื่อง (อ่าน StartedSession ต่อ) false = ยกเลิก</summary>
    public event Action<bool>? ResultChosen;

    private readonly ApiClient _apiClient;
    private readonly List<ClientMachineDto> _selectedClients;
    private readonly List<ClientMachineDto> _allClients;

    /// <summary>ไม่ null = เริ่มส่งจอสำเร็จอย่างน้อย 1 เครื่อง - DashboardWindow เปิด BroadcastWarningBarWindow ต่อ</summary>
    public ScreenBroadcastSession? StartedSession { get; private set; }

    public ScreenBroadcastSetupWindow(
        ApiClient apiClient,
        List<ClientMachineDto> selectedClients,
        List<ClientMachineDto> allClients)
    {
        InitializeComponent();

        _apiClient = apiClient;
        _selectedClients = selectedClients;
        _allClients = allClients;

        // P1-C: แล็บมีห้องเดียว - "ทั้งห้อง" = ทุกเครื่อง ไม่มีตัวเลือกห้อง
        TargetRoomRadio.Content = $"ทั้งห้อง ({_allClients.Count} เครื่อง)";

        TargetSelectedRadio.Content = _selectedClients.Count > 0
            ? $"เครื่องที่เลือกไว้ ({_selectedClients.Count} เครื่อง)"
            : "เครื่องที่เลือกไว้ (ยังไม่ได้เลือกเครื่องไหน)";
        TargetSelectedRadio.IsEnabled = _selectedClients.Count > 0;

        if (_selectedClients.Count > 0)
        {
            TargetSelectedRadio.IsChecked = true;
        }
        else
        {
            TargetRoomRadio.IsChecked = true;
        }

        RefreshSummary();
    }

    private void TargetRadio_Changed(object sender, RoutedEventArgs e) => RefreshSummary();

    private List<ClientMachineDto> ResolveTargets() =>
        TargetRoomRadio.IsChecked == true ? _allClients : _selectedClients;

    private void RefreshSummary()
    {
        var targets = ResolveTargets();
        var targetText = TargetRoomRadio.IsChecked == true
            ? "ทั้งห้อง"
            : $"{_selectedClients.Count} เครื่องที่เลือกไว้";

        var modeText = FullscreenLockedRadio.IsChecked == true ? "เต็มจอ + ล็อกอินพุต" : "หน้าต่างลอย";
        SummaryText.Text = $"สรุป: ส่งจอครูให้ {targetText} ({targets.Count} เครื่อง) แบบ{modeText}";
    }

    private async void StartButton_Click(object sender, RoutedEventArgs e)
    {
        var targets = ResolveTargets();
        var useRoom = TargetRoomRadio.IsChecked == true;

        if (!useRoom && _selectedClients.Count == 0)
        {
            SetStatus("ยังไม่ได้เลือกเครื่องไหนไว้ - กลับไปเลือกเครื่องก่อน หรือเลือกเป้าหมายเป็นห้องแทน", isError: true);
            return;
        }

        if (targets.Count == 0)
        {
            SetStatus("เป้าหมายที่เลือกไม่มีเครื่องอยู่เลย", isError: true);
            return;
        }

        StartButton.IsEnabled = false;
        SetStatus("กำลังส่งคำสั่งเริ่มดูจอครู...", isError: false);

        var viewerMode = FullscreenLockedRadio.IsChecked == true ? "FullscreenLocked" : "Windowed";
        var teacherDisplayName = string.IsNullOrWhiteSpace(_apiClient.DisplayName) ? _apiClient.Username : _apiClient.DisplayName;
        var payload = new { viewerMode, teacherDisplayName };

        var successCount = 0;
        foreach (var client in targets)
        {
            var success = await _apiClient.SendCommandAsync(client.ClientGuid, "StartScreenBroadcast", payload);
            if (success)
            {
                successCount++;
            }
        }

        if (successCount == 0)
        {
            StartButton.IsEnabled = true;
            SetStatus("ส่งคำสั่งไม่สำเร็จเลยทั้ง " + targets.Count + " เครื่อง - เครื่องอาจออฟไลน์หมดหรือ Server เข้าไม่ถึง", isError: true);
            return;
        }

        StartedSession = new ScreenBroadcastSession
        {
            Targets = targets,
            ViewerMode = viewerMode,
            TeacherDisplayName = teacherDisplayName,
            SuccessCount = successCount,
            FailCount = targets.Count - successCount,
            RoomName = useRoom ? "ทั้งห้อง" : null
        };

        ResultChosen?.Invoke(true);
    }

    private void SetStatus(string message, bool isError)
    {
        StatusText.Text = message;
        StatusText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, isError ? "Brush.Danger.Default" : "Brush.Text.Secondary");
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        ResultChosen?.Invoke(false);
    }
}
