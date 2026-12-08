using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using OnionProcOparetor.Console.Models;
using OnionProcOparetor.Console.Services;

namespace OnionProcOparetor.Console;

/// <summary>
/// P1-C (2026-11-11): หน้า "แจก / เก็บไฟล์" ในเมนู (กลุ่มเครื่องมือสอน, โมดูล teaching) ตาม wireframe p1-files
/// - งานเก็บอยู่ที่ Server ทั้งหมด: หน้านี้แค่ถามรายการ/สถานะจาก /api/files/collection-jobs (ปิด Console แล้วไม่หาย)
/// - สถานะรายเครื่องอัปเดตสดจาก SignalR "FileCollected" + รีเฟรชทุก 15 วิ ขณะหน้าเปิดอยู่
/// - ที่เก็บ Server + ดาวน์โหลด zip / รายไฟล์ (Console อยู่คนละเครื่องกับ Server)
/// - "ขอซ้ำ" = ส่งคำสั่ง CollectFile ซ้ำให้เครื่องที่ยังไม่ส่ง (เฉพาะงานที่ยังเปิดรับ)
/// - ไม่มี "ส่งไม่สำเร็จ" ตาม wireframe: Server ยังไม่บันทึกความล้มเหลวของการส่งรายเครื่อง (ดูรายงาน P1-C)
/// </summary>
public partial class FilesPage : UserControl
{
    private ApiClient? _apiClient;
    private LabHubClient? _labHubClient;
    private Func<List<ClientMachineDto>> _getClients = () => new();
    private Func<IReadOnlyList<ClientMachineDto>> _getSelected = () => Array.Empty<ClientMachineDto>();

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(15) };
    private bool _refreshing;
    private bool _suppressSelection;
    private int? _selectedJobId;
    private int? _selectedDistId;
    private CollectionJobListItem? _selectedJob;
    private List<CollectionRowVm> _rows = new();
    private List<DistributedFileHistoryItem> _distFiles = new();

    public FilesPage()
    {
        InitializeComponent();
        _timer.Tick += async (_, _) => await RefreshAsync();
        IsVisibleChanged += async (_, e) =>
        {
            if (e.NewValue is true)
            {
                _timer.Start();
                await RefreshAsync();
            }
            else
            {
                _timer.Stop();
            }
        };
    }

    /// <summary>เรียกครั้งเดียวจาก DashboardWindow · getClients = รายการเครื่องล่าสุด (ใช้ดูออนไลน์/ออฟไลน์), getSelected = เครื่องที่เลือกไว้ในแท็บ Clients</summary>
    public void Initialize(ApiClient apiClient, LabHubClient labHubClient,
        Func<List<ClientMachineDto>> getClients, Func<IReadOnlyList<ClientMachineDto>> getSelected)
    {
        _apiClient = apiClient;
        _labHubClient = labHubClient;
        _getClients = getClients;
        _getSelected = getSelected;
        labHubClient.FileCollected += OnFileCollected;
    }

    private void OnFileCollected(FileCollectedEvent e) => Dispatcher.BeginInvoke(async () =>
    {
        ToastService.Success($"{e.MachineName} ส่งไฟล์แล้ว ({e.JobName})");
        if (IsVisible)
        {
            await RefreshAsync();
        }
    });

    // ==================== รายการ/แท็บ ====================

    private void CollectTabButton_Click(object sender, RoutedEventArgs e) => ShowTab(collect: true);

    private void DistributeTabButton_Click(object sender, RoutedEventArgs e) => ShowTab(collect: false);

    private async void ShowTab(bool collect)
    {
        CollectTabButton.IsChecked = collect;
        DistributeTabButton.IsChecked = !collect;
        CollectView.Visibility = collect ? Visibility.Visible : Visibility.Collapsed;
        DistributeView.Visibility = collect ? Visibility.Collapsed : Visibility.Visible;
        await RefreshAsync();
    }

    private bool CollectTabActive => CollectTabButton.IsChecked == true;

    public async Task RefreshAsync()
    {
        if (_apiClient is null || _refreshing)
        {
            return;
        }

        _refreshing = true;
        try
        {
            // ป้ายแท็บ "เก็บไฟล์ (N เปิดรับอยู่)" ต้องถูกต้องแม้ดูแท็บแจกอยู่ - ถามรายการงานเสมอ
            var jobs = await _apiClient.GetCollectionJobsAsync();
            if (jobs is not null)
            {
                ApplyJobs(jobs.Select(j => new CollectionJobListItem(j)).ToList());
            }

            if (CollectTabActive)
            {
                if (_selectedJobId is { } id)
                {
                    await LoadJobDetailAsync(id);
                }
            }
            else
            {
                var dist = await _apiClient.GetDistributedFilesAsync();
                if (dist is not null)
                {
                    ApplyDistributed(dist.Select(d => new DistributedFileHistoryItem(d)).ToList());
                }
            }
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void ApplyJobs(List<CollectionJobListItem> jobs)
    {
        var open = jobs.Where(j => j.Dto.IsOpen).ToList();
        var closed = jobs.Where(j => !j.Dto.IsOpen).ToList();

        _suppressSelection = true;
        OpenJobsList.ItemsSource = open;
        ClosedJobsList.ItemsSource = closed;
        OpenJobsLabel.Visibility = open.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ClosedJobsLabel.Visibility = closed.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        CollectTabButton.Content = open.Count > 0 ? $"เก็บไฟล์ ({open.Count} เปิดรับอยู่)" : "เก็บไฟล์";

        // เลือกงานเดิมกลับ (หลังรีเฟรช) · ยังไม่เคยเลือก = งานแรกที่เปิดรับอยู่ ไม่มีก็งานล่าสุด
        var target = jobs.FirstOrDefault(j => j.Dto.Id == _selectedJobId) ?? open.FirstOrDefault() ?? closed.FirstOrDefault();
        _selectedJobId = target?.Dto.Id;
        _selectedJob = target;
        if (target is not null)
        {
            (open.Contains(target) ? OpenJobsList : ClosedJobsList).SelectedItem = target;
        }

        _suppressSelection = false;

        CollectEmpty.Visibility = target is null ? Visibility.Visible : Visibility.Collapsed;
        CollectDetail.Visibility = target is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void JobsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelection || sender is not ListBox { SelectedItem: CollectionJobListItem item } list)
        {
            return;
        }

        // เลือกจากรายการหนึ่ง = ล้างการเลือกของอีกรายการ (สองรายการแยกกันตามหัวข้อ เปิดรับอยู่/ปิดแล้ว)
        _suppressSelection = true;
        (ReferenceEquals(list, OpenJobsList) ? ClosedJobsList : OpenJobsList).SelectedItem = null;
        _suppressSelection = false;

        _selectedJobId = item.Dto.Id;
        _selectedJob = item;
        await LoadJobDetailAsync(item.Dto.Id);
    }

    private async Task LoadJobDetailAsync(int jobId)
    {
        if (_apiClient is null)
        {
            return;
        }

        var status = await _apiClient.GetCollectionJobStatusAsync(jobId);
        if (status is null || _selectedJobId != jobId)
        {
            return;
        }

        var onlineByGuid = _getClients().ToDictionary(c => c.ClientGuid, c => c.IsOnline, StringComparer.OrdinalIgnoreCase);
        _rows = status.Rows.Select(r => new CollectionRowVm(r, jobId,
            online: onlineByGuid.TryGetValue(r.ClientGuid, out var on) && on)).ToList();
        RowsGrid.ItemsSource = _rows;

        var sent = _rows.Count(r => r.Row.HasFile);
        var offline = _rows.Count(r => !r.Row.HasFile && !r.Online);
        var waiting = _rows.Count - sent - offline;
        ChipSent.Content = $"ส่งแล้ว {sent}";
        ChipWaiting.Content = $"ยังไม่ส่ง {waiting}";
        ChipOffline.Content = $"ออฟไลน์ {offline}";

        var job = _selectedJob?.Dto;
        JobTitleText.Text = status.Name;
        JobMetaText.Text = $"สร้าง {(job is null ? "-" : FormatDateTime(job.CreatedAt))}"
            + (string.IsNullOrEmpty(job?.CreatedByUsername) ? "" : $" โดย {job!.CreatedByUsername}")
            + $" · ชนิด {(string.IsNullOrWhiteSpace(status.FileNamePattern) ? "ทุกชนิด" : status.FileNamePattern)}"
            + (status.ClosesAt is { } closes ? $" · ปิดรับ {FormatDateTime(closes)}" : " · ไม่กำหนดเวลาปิด")
            + (status.IsOpen ? "" : " · ปิดแล้ว");
        JobFolderText.Text = $"เก็บที่ Server: {status.FolderPath} (แยกโฟลเดอร์ตามชื่อนักเรียน) · Console อยู่คนละเครื่องกับ Server จึงใช้ดาวน์โหลด zip";

        DownloadZipButton.Content = $"ดาวน์โหลด zip ({sent})";
        DownloadZipButton.IsEnabled = sent > 0;
        CloseJobButton.Visibility = status.IsOpen ? Visibility.Visible : Visibility.Collapsed;
        RerequestButton.Visibility = status.IsOpen ? Visibility.Visible : Visibility.Collapsed;
        RerequestButton.IsEnabled = _rows.Any(r => !r.Row.HasFile);
    }

    private static string FormatDateTime(DateTime utc) =>
        TimeDisplay.Text(utc);

    // ==================== ปุ่มหน้า ====================

    private void NewCollectButton_Click(object sender, RoutedEventArgs e) => OpenDialog(FilesWindow.DialogMode.Collect);

    private void NewDistributeButton_Click(object sender, RoutedEventArgs e) => OpenDialog(FilesWindow.DialogMode.Distribute);

    private void OpenDialog(FilesWindow.DialogMode mode)
    {
        if (_apiClient is null || Window.GetWindow(this) is not MainWindow mainWindow)
        {
            return;
        }

        var content = new FilesWindow(_apiClient, _labHubClient, _getSelected().ToList(), _getClients(), mode);
        content.CloseRequested += () => mainWindow.DialogHost.CloseTop(null);
        mainWindow.DialogHost.Push(content, async _ =>
        {
            _selectedJobId = null; // งานใหม่ล่าสุดอยู่บนสุดของรายการเปิดรับ - เลือกอัตโนมัติ
            _selectedDistId = null;
            ShowTab(collect: mode != FilesWindow.DialogMode.Distribute);
            await Task.CompletedTask;
        });
    }

    private async void CloseJobButton_Click(object sender, RoutedEventArgs e)
    {
        if (_apiClient is null || _selectedJobId is not { } jobId)
        {
            return;
        }

        if (!ConfirmWindow.Show($"ปิดรับงาน \"{_selectedJob?.Dto.Name}\" ? นักเรียนจะส่งไฟล์เพิ่มไม่ได้อีก",
                "ปิดรับไฟล์", Window.GetWindow(this), "ปิดรับ"))
        {
            return;
        }

        if (await _apiClient.CloseCollectionJobAsync(jobId))
        {
            ToastService.Success("ปิดรับไฟล์แล้ว");
        }
        else
        {
            ToastService.Error("ปิดงานไม่สำเร็จ");
        }

        await RefreshAsync();
    }

    /// <summary>"ขอซ้ำ" - ส่งคำสั่ง CollectFile (jobId เดิม) ให้เครื่องที่ยังไม่ส่ง · ออฟไลน์ก็ส่ง (ได้ตอนกลับมาออนไลน์ ตามอายุคำสั่ง)</summary>
    private void RerequestButton_Click(object sender, RoutedEventArgs e)
    {
        if (_apiClient is null || _selectedJobId is not { } jobId || Window.GetWindow(this) is not MainWindow mainWindow)
        {
            return;
        }

        var missing = _rows.Where(r => !r.Row.HasFile).ToList();
        if (missing.Count == 0)
        {
            return;
        }

        var batchId = Guid.NewGuid().ToString("N");
        var payload = new { jobId };
        var api = _apiClient;
        var request = new ActionReportRequest
        {
            ActionLabel = $"ขอไฟล์ซ้ำ \"{_selectedJob?.Dto.Name}\"",
            BatchId = batchId,
            Rows = missing.Select(r => new ActionReportRow { ClientGuid = r.Row.ClientGuid, MachineName = r.Row.MachineName }).ToList(),
            SendAsync = async row =>
            {
                var (commandId, err) = await api.SendCommandTrackedAsync(row.ClientGuid, "CollectFile", payload, batchId);
                if (commandId is null)
                {
                    return (false, err);
                }

                row.CommandId = commandId;
                return (true, null);
            }
        };

        var report = new ActionReportWindow(_apiClient, _labHubClient, request);
        report.CloseRequested += () => mainWindow.DialogHost.CloseTop(null);
        mainWindow.DialogHost.Push(report, _ => { });
    }

    private async void DownloadZipButton_Click(object sender, RoutedEventArgs e)
    {
        if (_apiClient is null || _selectedJobId is not { } jobId)
        {
            return;
        }

        DownloadZipButton.IsEnabled = false;
        var (bytes, fileName, error) = await _apiClient.DownloadCollectionZipAsync(jobId);
        DownloadZipButton.IsEnabled = true;
        if (bytes is null)
        {
            ToastService.Error(error ?? "ดาวน์โหลดไม่สำเร็จ");
            return;
        }

        SaveBytes(bytes, fileName ?? "collected-files.zip", "Zip files (*.zip)|*.zip|ทุกไฟล์ (*.*)|*.*");
    }

    private async void RowDownloadButton_Click(object sender, RoutedEventArgs e)
    {
        if (_apiClient is null || sender is not Button { Tag: CollectionRowVm row })
        {
            return;
        }

        var (bytes, fileName, error) = await _apiClient.DownloadCollectedFileAsync(row.JobId, row.Row.ClientGuid);
        if (bytes is null)
        {
            ToastService.Error(error ?? "ดาวน์โหลดไม่สำเร็จ");
            return;
        }

        SaveBytes(bytes, fileName ?? row.Row.FileName ?? "file", "ทุกไฟล์ (*.*)|*.*");
    }

    private static void SaveBytes(byte[] bytes, string suggestedName, string filter)
    {
        var dialog = new SaveFileDialog { Title = "บันทึกไฟล์", FileName = suggestedName, Filter = filter };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            File.WriteAllBytes(dialog.FileName, bytes);
            ToastService.Success($"บันทึก '{Path.GetFileName(dialog.FileName)}' แล้ว ({Math.Max(1, bytes.Length / 1024)} KB)");
        }
        catch (Exception ex)
        {
            ToastService.Error($"บันทึกไฟล์ไม่สำเร็จ: {ex.Message}");
        }
    }

    // ==================== แท็บแจกไฟล์ ====================

    private void ApplyDistributed(List<DistributedFileHistoryItem> files)
    {
        _distFiles = files;
        _suppressSelection = true;
        DistributedList.ItemsSource = files;
        var target = files.FirstOrDefault(f => f.Dto.Id == _selectedDistId) ?? files.FirstOrDefault();
        _selectedDistId = target?.Dto.Id;
        DistributedList.SelectedItem = target;
        _suppressSelection = false;

        DistributeEmpty.Visibility = target is null ? Visibility.Visible : Visibility.Collapsed;
        DistributeDetail.Visibility = target is null ? Visibility.Collapsed : Visibility.Visible;
        ShowDistributedDetail(target);
    }

    private void DistributedList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelection || DistributedList.SelectedItem is not DistributedFileHistoryItem item)
        {
            return;
        }

        _selectedDistId = item.Dto.Id;
        ShowDistributedDetail(item);
    }

    private void ShowDistributedDetail(DistributedFileHistoryItem? item)
    {
        if (item is null)
        {
            return;
        }

        var d = item.Dto;
        DistTitleText.Text = d.FileName;
        DistMetaText.Text = $"แจก {FormatDateTime(d.UploadedAt)} โดย {d.UploadedByUsername} · {Math.Max(1, d.SizeBytes / 1024)} KB · "
            + $"ได้รับแล้ว {d.Rows.Count(r => r.Status == "received")}/{d.Rows.Count}";
        DistRowsGrid.ItemsSource = d.Rows;
    }

    // ==================== view models ====================

    private sealed class CollectionJobListItem
    {
        public CollectionJobListItem(CollectionJobListItemDto dto) => Dto = dto;
        public CollectionJobListItemDto Dto { get; }
        public string Name => Dto.Name;

        public string SummaryText => Dto.IsOpen
            ? $"ส่งแล้ว {Dto.CollectedCount}/{Dto.TotalCount} · " + (Dto.ClosesAt is { } c ? $"ปิดรับ {TimeDisplay.ToDisplay(c):HH:mm}" : "ไม่มีเวลาปิด")
            : $"{Dto.CollectedCount}/{Dto.TotalCount} · ปิด {TimeDisplay.Text(Dto.ClosesAt ?? Dto.CreatedAt)}";
    }

    private sealed class DistributedFileHistoryItem
    {
        public DistributedFileHistoryItem(DistributedFileHistoryDto dto) => Dto = dto;
        public DistributedFileHistoryDto Dto { get; }
        public string FileName => Dto.FileName;

        public string SummaryText =>
            $"ได้รับ {Dto.Rows.Count(r => r.Status == "received")}/{Dto.Rows.Count} · {TimeDisplay.Text(Dto.UploadedAt)}";
    }

    private sealed class CollectionRowVm
    {
        public CollectionRowVm(CollectionStatusRowDto row, int jobId, bool online)
        {
            Row = row;
            JobId = jobId;
            Online = online;
        }

        public CollectionStatusRowDto Row { get; }
        public int JobId { get; }
        public bool Online { get; }
        public string MachineName => Row.MachineName;
        public string StudentDisplayText => Row.StudentDisplayText;
        public string StatusLabel => Row.HasFile ? "ส่งแล้ว" : Online ? "ยังไม่ส่ง" : "ออฟไลน์";
        public string StatusTag => Row.HasFile ? "Online" : Online ? "Warning" : "Offline";
        public string FileText => Row.FileName ?? "-";
        public string CollectedAtText => Row.CollectedAt is { } t ? TimeDisplay.ToDisplay(t).ToString("HH:mm") : "-";
        public Visibility DownloadVisibility => Row.HasFile ? Visibility.Visible : Visibility.Collapsed;
    }
}
