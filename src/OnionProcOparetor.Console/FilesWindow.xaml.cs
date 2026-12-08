using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using OnionProcOparetor.Console.Models;
using OnionProcOparetor.Console.Services;

namespace OnionProcOparetor.Console;

/// <summary>
/// "แจก / เก็บไฟล์" (WP4-3, 2026-11-01) - ดู wireframe docs/wireframes/tc-files.dc.html และ doc comment
/// ใน .xaml สำหรับจุดที่ต่างจาก wireframe ตั้งใจ เปิดจากแถบคำสั่งของ Clients (ดู
/// DashboardWindow.FilesButton_Click)
///
/// ต่างจาก OpenUrlWindow ตรงที่ไม่ปิดตัวเองแล้วฝาก PendingReport ให้ Dashboard เปิดหน้า report ต่อ -
/// หน้าต่างนี้ต้องอยู่ค้างไว้เพื่อโชว่สถานะงานเก็บไฟล์ (ตาราง + "ได้ X/Y") ต่อเนื่อง จึงเปิด
/// ActionReportWindow เองตรงๆ (Show แบบ non-modal ซ้อนขึ้นมาอีกบาน) ทั้งตอนแจกไฟล์และตอนส่ง command
/// "CollectFile" ให้เครื่องเป้าหมาย - pattern เดียวกับที่ DashboardWindow ทำ แค่เรียกจากที่นี่แทน
/// </summary>
public partial class FilesWindow : UserControl
{
    /// <summary>UI-3c (2026-11-03): raise ตอนกดปิด - caller (DialogHost) ปิด host เอง</summary>
    public event System.Action? CloseRequested;

    private readonly ApiClient _apiClient;
    private readonly LabHubClient? _labHubClient;
    private readonly List<ClientMachineDto> _selectedClients;
    private readonly List<ClientMachineDto> _allClients;
    private string? _distributeFilePath;
    private int _maxFileSizeMb = 100;
    private int? _currentJobId;

    /// <summary>P1-C: เปิดจากหน้าแจก/เก็บไฟล์ทีละโหมด (ปุ่ม "แจกไฟล์ใหม่…" / "ขอไฟล์จากนักเรียน…") · Both = เปิดจากแถบคำสั่ง Clients เดิม</summary>
    public enum DialogMode { Both, Distribute, Collect }

    public FilesWindow(
        ApiClient apiClient,
        LabHubClient? labHubClient,
        List<ClientMachineDto> selectedClients,
        List<ClientMachineDto> allClients,
        DialogMode mode = DialogMode.Both)
    {
        InitializeComponent();

        _apiClient = apiClient;
        _labHubClient = labHubClient;
        _selectedClients = selectedClients;
        _allClients = allClients;

        // แล็บมีห้องเดียว (P1-C): "ทั้งห้อง" = ทุกเครื่อง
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

        if (mode == DialogMode.Distribute)
        {
            CollectPanel.Visibility = Visibility.Collapsed;
            GapColumn.Width = new GridLength(0);
            CollectColumn.Width = new GridLength(0);
            RootCard.Width = 460;
            RootCard.MaxWidth = 460;
            RootCard.Height = 480;
        }
        else if (mode == DialogMode.Collect)
        {
            DistributePanel.Visibility = Visibility.Collapsed;
            GapColumn.Width = new GridLength(0);
            DistributeColumn.Width = new GridLength(0);
            RootCard.Width = 620;
            RootCard.MaxWidth = 620;
        }

        Loaded += async (_, _) => await LoadFileTransferSettingsAsync();
    }

    private async Task LoadFileTransferSettingsAsync()
    {
        var settings = await _apiClient.GetFileTransferSettingsAsync();
        _maxFileSizeMb = settings.MaxFileSizeMb;
        DistributeMaxSizeText.Text = $"สูงสุด {_maxFileSizeMb} MB ต่อครั้ง";
    }

    private void TargetRadio_Changed(object sender, RoutedEventArgs e)
    {
        // ไม่มี logic เพิ่มเติม - แค่ trigger re-render ของ summary/ปุ่มถ้าต้องมีในอนาคต (ดู
        // OpenUrlWindow.RefreshSummary ที่ทำแบบเดียวกัน) รอบนี้ยังไม่มี summary text แยกจึงเว้นว่างไว้
    }

    /// <summary>เป้าหมายปัจจุบัน - ใช้ร่วมกันทั้งแจกไฟล์และเก็บงาน (ดู comment บนคลาสนี้)</summary>
    private (List<ClientMachineDto> Targets, int? RoomId) ResolveTargets() =>
        TargetRoomRadio.IsChecked == true ? (_allClients, null) : (_selectedClients, null);

    // ==================== แจกไฟล์ ====================

    private void ChooseDistributeFileButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "เลือกไฟล์แจก", CheckFileExists = true };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        var info = new FileInfo(dialog.FileName);
        var maxBytes = (long)_maxFileSizeMb * 1024 * 1024;
        if (info.Length > maxBytes)
        {
            SetDistributeStatus($"ไฟล์นี้ใหญ่เกินกำหนด ({info.Length / 1024 / 1024} MB > สูงสุด {_maxFileSizeMb} MB)", isError: true);
            _distributeFilePath = null;
            DistributeFileText.Text = "ยังไม่ได้เลือกไฟล์";
            return;
        }

        _distributeFilePath = dialog.FileName;
        DistributeFileText.Text = $"{info.Name} · {info.Length / 1024} KB";
        SetDistributeStatus(string.Empty, isError: false);
    }

    private async void DistributeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_distributeFilePath is null)
        {
            SetDistributeStatus("กรุณาเลือกไฟล์ก่อน", isError: true);
            return;
        }

        var (targets, _) = ResolveTargets();
        if (targets.Count == 0)
        {
            SetDistributeStatus("เป้าหมายที่เลือกไม่มีเครื่องอยู่เลย (ดูตัวเลือก \"ส่งไปที่\" ด้านบน)", isError: true);
            return;
        }

        DistributeButton.IsEnabled = false;
        SetDistributeStatus("กำลังอัปโหลดไฟล์ขึ้น Server...", isError: false);

        var (result, error) = await _apiClient.UploadDistributedFileAsync(_distributeFilePath, OpenAfterDownloadCheck.IsChecked == true);
        DistributeButton.IsEnabled = true;

        if (result is null)
        {
            SetDistributeStatus(error ?? "อัปโหลดไฟล์ไม่สำเร็จ", isError: true);
            return;
        }

        SetDistributeStatus($"อัปโหลด '{result.FileName}' สำเร็จ - กำลังส่งคำสั่งดาวน์โหลดให้ {targets.Count} เครื่อง", isError: false);

        var batchId = Guid.NewGuid().ToString("N");
        var payload = new { distributedFileId = result.Id, openAfterDownload = OpenAfterDownloadCheck.IsChecked == true };

        var request = new ActionReportRequest
        {
            ActionLabel = $"แจกไฟล์ '{result.FileName}'",
            BatchId = batchId,
            Rows = targets.Select(c => new ActionReportRow { ClientGuid = c.ClientGuid, MachineName = c.MachineName }).ToList(),
            SendAsync = async row =>
            {
                var (commandId, err) = await _apiClient.SendCommandTrackedAsync(row.ClientGuid, "DownloadFile", payload, batchId);
                if (commandId is null)
                {
                    return (false, err);
                }

                row.CommandId = commandId;
                return (true, null);
            }
        };

        if (Window.GetWindow(this) is MainWindow mainWindow)
        {
            var report = new ActionReportWindow(_apiClient, _labHubClient, request);
            report.CloseRequested += () => mainWindow.DialogHost.CloseTop(null);
            mainWindow.DialogHost.Push(report, _ => { });
        }
    }

    private void SetDistributeStatus(string message, bool isError)
    {
        DistributeStatusText.Text = message;
        DistributeStatusText.SetResourceReference(TextBlock.ForegroundProperty, isError ? "Brush.Danger.Default" : "Brush.Text.Secondary");
    }

    // ==================== เก็บงาน ====================

    private async void CollectNowButton_Click(object sender, RoutedEventArgs e)
    {
        var jobName = JobNameBox.Text.Trim();
        if (string.IsNullOrEmpty(jobName))
        {
            SetCollectSummary("กรุณาตั้งชื่องานก่อน", isError: true);
            return;
        }

        var (targets, roomId) = ResolveTargets();
        if (targets.Count == 0)
        {
            SetCollectSummary("เป้าหมายที่เลือกไม่มีเครื่องอยู่เลย (ดูตัวเลือก \"ส่งไปที่\" ด้านบน)", isError: true);
            return;
        }

        DateTime? closesAt = null;
        var minutesText = ClosesInMinutesBox.Text.Trim();
        if (!string.IsNullOrEmpty(minutesText))
        {
            if (!int.TryParse(minutesText, out var minutes) || minutes <= 0)
            {
                SetCollectSummary("\"ปิดรับใน (นาที)\" ต้องเป็นจำนวนเต็มบวก หรือเว้นว่างไว้", isError: true);
                return;
            }
            closesAt = DateTime.UtcNow.AddMinutes(minutes);
        }

        var fileNamePattern = string.IsNullOrWhiteSpace(FilePatternBox.Text) ? null : FilePatternBox.Text.Trim();

        CollectNowButton.IsEnabled = false;
        var (job, error) = await _apiClient.CreateCollectionJobAsync(jobName, fileNamePattern, closesAt, roomId);
        CollectNowButton.IsEnabled = true;

        if (job is null)
        {
            SetCollectSummary(error ?? "สร้างงานเก็บไฟล์ไม่สำเร็จ", isError: true);
            return;
        }

        _currentJobId = job.Id;
        RefreshStatusButton.IsEnabled = true;
        CloseJobButton.IsEnabled = true;
        DownloadZipButton.IsEnabled = true;
        SetCollectSummary($"สร้างงาน '{job.Name}' แล้ว - กำลังส่งคำขอให้ {targets.Count} เครื่อง", isError: false);

        var batchId = Guid.NewGuid().ToString("N");
        var payload = new { jobId = job.Id };

        var request = new ActionReportRequest
        {
            ActionLabel = $"เก็บไฟล์งาน '{job.Name}'",
            BatchId = batchId,
            Rows = targets.Select(c => new ActionReportRow { ClientGuid = c.ClientGuid, MachineName = c.MachineName }).ToList(),
            SendAsync = async row =>
            {
                var (commandId, err) = await _apiClient.SendCommandTrackedAsync(row.ClientGuid, "CollectFile", payload, batchId);
                if (commandId is null)
                {
                    return (false, err);
                }

                row.CommandId = commandId;
                return (true, null);
            }
        };

        if (Window.GetWindow(this) is MainWindow mainWindow)
        {
            var report = new ActionReportWindow(_apiClient, _labHubClient, request);
            report.CloseRequested += () => mainWindow.DialogHost.CloseTop(null);
            mainWindow.DialogHost.Push(report, _ => { });
        }

        await RefreshCollectionStatusAsync();
    }

    private async void RefreshStatusButton_Click(object sender, RoutedEventArgs e) => await RefreshCollectionStatusAsync();

    /// <summary>
    /// ครูกด "ปิดงาน" เอง (WP4-3 fix, 2026-11-03 - บั๊กที่พบจากการทดสอบจริง: endpoint
    /// POST /api/files/collection-jobs/{id}/close และ ApiClient.CloseCollectionJobAsync มีอยู่แล้วตั้งแต่
    /// ตอนสร้าง WP4-3 แต่ไม่มีปุ่มไหนในหน้านี้เรียกมันเลย - ครูเลยปิดรับไฟล์ก่อนเวลาไม่ได้จริงถ้าไม่ได้
    /// ตั้ง "ปิดรับใน (นาที)" ไว้ล่วงหน้าตอนสร้างงาน) ปิดแล้วรีเฟรชสถานะทันทีให้เห็น "ปิดงานแล้ว"
    /// </summary>
    private async void CloseJobButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentJobId is not { } jobId)
        {
            return;
        }

        CloseJobButton.IsEnabled = false;
        var success = await _apiClient.CloseCollectionJobAsync(jobId);
        if (!success)
        {
            SetCollectSummary("ปิดงานไม่สำเร็จ", isError: true);
            CloseJobButton.IsEnabled = true;
            return;
        }

        await RefreshCollectionStatusAsync();
    }

    private async Task RefreshCollectionStatusAsync()
    {
        if (_currentJobId is not { } jobId)
        {
            return;
        }

        var status = await _apiClient.GetCollectionJobStatusAsync(jobId);
        if (status is null)
        {
            SetCollectSummary("ดึงสถานะงานเก็บไฟล์ไม่สำเร็จ", isError: true);
            return;
        }

        StatusGrid.ItemsSource = status.Rows;
        var missing = status.TotalCount - status.CollectedCount;
        SetCollectSummary(
            $"ได้ {status.CollectedCount}/{status.TotalCount}" + (missing > 0 ? $" · ไม่มีไฟล์ {missing} คน" : "") +
            (status.IsOpen ? "" : " · ปิดงานแล้ว"),
            isError: false);

        // "เปิดโฟลเดอร์ที่เก็บ" ใช้งานได้จริงเฉพาะตอนที่โฟลเดอร์นี้มองเห็นจากเครื่อง Console เอง (ตอน dev ที่
        // Server ทดลองรันในเครื่องเดียวกัน) - ส่วนใหญ่ไม่ใช่ (Server จริงอยู่ที่ 192.168.1.249 ส่วน Console
        // รันบนเครื่องครูแต่ละคน ดู CLAUDE.md) ซ่อนปุ่มไปเลยแทนที่จะโชว่ปุ่มที่กดแล้วพังเกือบทุกครั้ง (2026-11-03
        // แก้ตามที่ผู้ใช้แจ้ง) - "ดาวน์โหลดทั้งหมด (.zip)" ด้านล่างคือทางที่ใช้ได้จริงในแล็บแทน
        OpenFolderButton.Visibility = !string.IsNullOrWhiteSpace(status.FolderPath) && Directory.Exists(status.FolderPath)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void OpenFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentJobId is null)
        {
            return;
        }

        _ = OpenFolderAsync();
    }

    private async Task OpenFolderAsync()
    {
        if (_currentJobId is not { } jobId)
        {
            return;
        }

        var status = await _apiClient.GetCollectionJobStatusAsync(jobId);
        if (status is null || string.IsNullOrWhiteSpace(status.FolderPath))
        {
            SetCollectSummary("ดึงสถานะงานเก็บไฟล์ไม่สำเร็จ", isError: true);
            return;
        }

        try
        {
            // ปุ่มนี้โชว่เฉพาะตอน RefreshCollectionStatusAsync เจอว่าโฟลเดอร์มองเห็นได้จากเครื่องนี้แล้ว (ดู
            // comment ที่นั่น) แต่เช็คซ้ำอีกชั้นเพราะอาจมีคนลบโฟลเดอร์ไปเองระหว่างนั้น (race เล็กน้อย)
            if (Directory.Exists(status.FolderPath))
            {
                System.Diagnostics.Process.Start("explorer.exe", $"\"{status.FolderPath}\"");
            }
            else
            {
                SetCollectSummary("โฟลเดอร์นี้หายไปแล้ว (อาจถูกลบระหว่างนั้น) - กดรีเฟรชอีกครั้ง", isError: true);
                OpenFolderButton.Visibility = Visibility.Collapsed;
            }
        }
        catch (Exception ex)
        {
            SetCollectSummary($"เปิดโฟลเดอร์ไม่สำเร็จ: {ex.Message}", isError: true);
        }
    }

    /// <summary>
    /// "ดาวน์โหลดทั้งหมด (.zip)" (2026-11-03 - แก้ตามที่ผู้ใช้แจ้ง: Console ของครูไม่ได้รันอยู่บนเครื่อง
    /// Server เลยในทางปฏิบัติ ปุ่ม "เปิดโฟลเดอร์ที่เก็บ" ใช้งานจริงไม่ได้เกือบทุกกรณี) ให้ครูเลือกที่เก็บ
    /// ไฟล์ .zip เองผ่าน SaveFileDialog ธรรมดา แล้วเขียน byte[] ที่ได้จาก Server ลงไฟล์ตรงๆ
    /// </summary>
    private async void DownloadZipButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentJobId is not { } jobId)
        {
            return;
        }

        DownloadZipButton.IsEnabled = false;
        SetCollectSummary("กำลังดาวน์โหลด .zip จาก Server...", isError: false);

        var (bytes, fileName, error) = await _apiClient.DownloadCollectionZipAsync(jobId);
        DownloadZipButton.IsEnabled = true;

        if (bytes is null)
        {
            SetCollectSummary(error ?? "ดาวน์โหลดไม่สำเร็จ", isError: true);
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "บันทึกไฟล์ที่เก็บได้",
            FileName = fileName ?? "collected-files.zip",
            Filter = "Zip files (*.zip)|*.zip|ทุกไฟล์ (*.*)|*.*",
            DefaultExt = ".zip"
        };

        if (dialog.ShowDialog() != true)
        {
            SetCollectSummary(string.Empty, isError: false);
            return;
        }

        try
        {
            await File.WriteAllBytesAsync(dialog.FileName, bytes);
            SetCollectSummary($"บันทึก '{Path.GetFileName(dialog.FileName)}' แล้ว ({bytes.Length / 1024} KB)", isError: false);
        }
        catch (Exception ex)
        {
            SetCollectSummary($"บันทึกไฟล์ไม่สำเร็จ: {ex.Message}", isError: true);
        }
    }

    private void SetCollectSummary(string message, bool isError)
    {
        CollectSummaryText.Text = message;
        CollectSummaryText.SetResourceReference(TextBlock.ForegroundProperty, isError ? "Brush.Danger.Default" : "Brush.Text.Secondary");
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();
}
