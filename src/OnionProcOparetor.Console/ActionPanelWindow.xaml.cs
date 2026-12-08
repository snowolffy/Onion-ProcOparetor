using System.Windows;
using System.Windows.Controls;
using OnionProcOparetor.UI.Controls;
using OnionProcOparetor.Console.Models;
using OnionProcOparetor.Console.Services;

namespace OnionProcOparetor.Console;

/// <summary>
/// Panel รวม action ทั้งหมดที่ทำกับเครื่อง client ได้ - ใช้ทั้ง 2 โหมด:
/// - Single: เปิดจากปุ่ม ACTIONS ต่อแถวใน ClientsGrid (ทำกับเครื่องเดียว มี Settings/Delete ให้ด้วย)
/// - Bulk: เปิดจากปุ่ม ACTIONS บน header (multi-select) - ไม่มี Settings/Delete (เสี่ยงเกินไปถ้าทำ
///   เป็น bulk) แต่เพิ่มตัวเลือกว่าจะ apply กับ "เครื่องที่เลือกไว้" หรือ "ทุกเครื่อง" แทน BroadcastMessageWindow
///   ที่มี pattern เดียวกันอยู่แล้ว
/// แทนที่ ContextMenu เดิม (ClientActionsButton_Click) และปุ่มแยกบน header (Toggle/Shutdown/Restart Selected)
/// </summary>
public partial class ActionPanelWindow : UserControl
{
    /// <summary>UI-3c (2026-11-03): raise ครั้งเดียวตอน panel ปิดตัวเอง (ทุกจุดที่เดิมเซ็ต
    /// DialogResult + Close()) - caller (DashboardWindow.RunActionPanelAsync) อ่าน DataChanged/
    /// PendingReport/ViewScreenRequested/ฯลฯ ต่อจากนี้เหมือนเดิมทุกประการ แค่เปลี่ยนจาก "หลัง
    /// ShowDialog() คืนค่า" เป็น "หลัง Closed ยิง"</summary>
    public event System.Action? Closed;

    /// <summary>P2-C2: ครูกด "บังคับ logout นักเรียน" - DashboardWindow เป็นคนทำจริง (ถาม sessionId สดจาก Server แล้วสั่ง)</summary>
    public event System.Action<ClientMachineDto>? ForceLogoutRequested;

    /// <summary>ต้องตรงกับฝั่ง Agent (PowerActionPayload.MinDelaySeconds) - validate ทั้ง 2 ฝั่ง</summary>
    public const int MinDelaySeconds = 1;

    /// <summary>ต้องตรงกับฝั่ง Agent (PowerActionPayload.MaxDelaySeconds) - validate ทั้ง 2 ฝั่ง</summary>
    public const int MaxDelaySeconds = 120;

    /// <summary>ค่าเดิมที่ Agent เคย hardcode ไว้ - คงเป็น default เพื่อไม่เปลี่ยนพฤติกรรมที่ครูคุ้นเคย</summary>
    public const int DefaultDelaySeconds = 10;

    private readonly ApiClient _apiClient;
    private readonly bool _isBulk;
    private ClientMachineDto? _singleClient;
    private List<ClientMachineDto> _selectedClients;
    private List<ClientMachineDto> _allClients;


    /// <summary>true ถ้ามี action ใดๆ ที่แก้ข้อมูลไปแล้ว - DashboardWindow ใช้ตัดสินใจว่าต้อง reload หรือไม่</summary>
    public bool DataChanged { get; private set; }

    /// <summary>
    /// ไม่ null ถ้าผู้ใช้กด VIEW SCREEN - DashboardWindow (เจ้าของ panel นี้) เป็นคนต่อ RfbClient จริง
    /// เองทั้งหมด (ดู DashboardWindow.ShowVncViewAsync) panel นี้แค่ "ส่งสัญญาณ" กลับไปแล้วปิดตัวเองเท่านั้น
    /// - single-client mode เท่านั้น
    /// </summary>
    public ClientMachineDto? ViewScreenRequested { get; private set; }

    /// <summary>
    /// ไม่ null ถ้าผู้ใช้กด VIEW RUNNING PROCESSES... - DashboardWindow เป็นคนเปิด RunningProcessesWindow
    /// จริงทั้งหมด (ดู DashboardWindow.RunActionPanelAsync) panel นี้แค่ "ส่งสัญญาณ" กลับไปแล้วปิดตัวเองเท่านั้น
    /// - single-client mode เท่านั้น (เหตุผลเดียวกับ ViewScreenRequested)
    /// </summary>
    public ClientMachineDto? ViewProcessesRequested { get; private set; }

    /// <summary>
    /// ไม่ null ถ้าผู้ใช้กด PENDING COMMANDS... - DashboardWindow เป็นคนเปิด PendingCommandsWindow
    /// จริง (เหตุผลเดียวกับ ViewProcessesRequested) - single-client mode เท่านั้น
    /// </summary>
    public ClientMachineDto? ViewPendingCommandsRequested { get; private set; }

    /// <summary>
    /// ไม่ null = ครูกด action ที่ต้องมีหน้ารายงานผล DashboardWindow จะเปิด ActionReportWindow
    /// ต่อทันทีหลัง panel นี้ปิดลง (ดู DashboardWindow.OpenActionPanelAsync)
    ///
    /// ทำไมไม่เปิดหน้า report เองตรงนี้: panel นี้ถูกเปิดด้วย ShowDialog() (modal) ถ้าเปิด
    /// หน้าต่างใหม่ก่อนปิดตัวเองจะกลายเป็นซ้อนกัน 2 ชั้น ซึ่งโจทย์ห้ามไว้ ("ปิด ActionPanelWindow
    /// แล้วเปิดหน้านี้ต่อ ไม่ซ้อนกัน") - ฝากไว้ให้ Dashboard เปิดแทนจึงไม่มีการซ้อนกันเลย
    /// </summary>
    public ActionReportRequest? PendingReport { get; private set; }

    /// <summary>
    /// Single-client mode - เปิดจากปุ่มคำสั่งของเครื่องนั้น
    ///
    /// <paramref name="alreadyViewingScreen"/> = เปิดมาจากหน้าดูจอเต็มจอ จึงซ่อนปุ่ม "ดูหน้าจอ" ทิ้ง
    /// เพราะครูกำลังดูจอเครื่องนั้นอยู่แล้ว และถ้ากดจริงมันจะสลับไปแท็บ Screen View ทั้งที่ overlay
    /// เต็มจอยังคลุมอยู่ = จอค้างงง
    /// </summary>
    public ActionPanelWindow(ApiClient apiClient, ClientMachineDto client, bool alreadyViewingScreen = false)
    {
        InitializeComponent();
        _apiClient = apiClient;
        _isBulk = false;
        _singleClient = client;
        _selectedClients = new List<ClientMachineDto> { client };
        _allClients = _selectedClients;

        DelaySecondsBox.Text = DefaultDelaySeconds.ToString();
        HeaderText.Text = $"คำสั่ง - {client.MachineName}";
        TargetPanel.Visibility = Visibility.Collapsed;
        SettingsButton.Visibility = Visibility.Visible;
        ConfigRuleButton.Visibility = Visibility.Visible;
        DeleteButton.Visibility = Visibility.Visible;
        ViewScreenButton.Visibility = alreadyViewingScreen ? Visibility.Collapsed : Visibility.Visible;
        ViewProcessesButton.Visibility = Visibility.Visible;
        PendingCommandsButton.Visibility = Visibility.Visible;
        ApplyClientState(client);
        ApplyTailscaleVisibility();
        ApplyGroupVisibility();
    }

    /// <summary>P2-C2: ข้อความ/ปุ่มที่ขึ้นกับสถานะเครื่อง (เปิด-ปิดกฎ, มีนักเรียน login อยู่ไหม) - เรียกซ้ำได้ทุกรอบ refresh
    /// โดยไม่สร้างแผงใหม่ (ไม่เสียค่าที่พิมพ์ค้างในช่องหน่วงเวลา / โฟกัส)</summary>
    private void ApplyClientState(ClientMachineDto client)
    {
        ToggleButton.Content = client.IsEnabled
            ? "ปิดการบังคับใช้กฎ (เครื่องนี้)"
            : "เปิดการบังคับใช้กฎ (เครื่องนี้)";
        ForceLogoutButton.Visibility = client.HasActiveStudent ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>P2-C2: อัปเดตสถานะเครื่องเดิมที่แผงแสดงอยู่ (โหมดเครื่องเดียว)</summary>
    public void UpdateClient(ClientMachineDto client)
    {
        if (_singleClient is null)
        {
            return;
        }

        _singleClient = client;
        _selectedClients = new List<ClientMachineDto> { client };
        _allClients = _selectedClients;
        ApplyClientState(client);
    }

    /// <summary>
    /// P2-C2: โหมดฝัง - ใช้เป็นเนื้อหาในแผงข้างของ Clients ตัวเดียว (inspector ถือหัว/ป้ายสถานะ/ปุ่มปิดเอง)
    /// ไม่วาดหัว กรอบ ปุ่มปิด และไม่มี ScrollViewer ของตัวเอง (inspector เลื่อนให้)
    /// </summary>
    public void ShowEmbedded()
    {
        RootBorder.Background = System.Windows.Media.Brushes.Transparent;
        RootBorder.BorderThickness = new Thickness(0);
        RootGrid.Margin = new Thickness(0);
        HeaderRow.Visibility = Visibility.Collapsed;
        CloseOrClearButton.Visibility = Visibility.Collapsed;
        RootScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;

        if (_isBulk)
        {
            // P2-L1: หลายเครื่องฝังในแผงข้างตัวเดียว - เป้าหมายคือเครื่องที่เลือกเสมอ (ไม่มีตัวเลือก "ทุกเครื่อง" ซ้ำ)
            // และปุ่มล็อก/ปลดล็อกอยู่ด้านบนของแผงหลายเครื่องแล้ว (ถามยืนยัน + ข้อความทับจอ) จึงซ่อนแถวนี้กันซ้ำ
            TargetPanel.Visibility = Visibility.Collapsed;
            LockRow.Visibility = Visibility.Collapsed;
            ApplyToSelectedRadio.IsChecked = ApplyToSelectedRadio.IsEnabled;
        }
    }

    /// <summary>ScrollViewer ซ้อน (โหมดฝัง) กินล้อเมาส์ - ส่งต่อให้ ScrollViewer ของ inspector ข้างบน</summary>
    private void RootScroll_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        if (RootScroll.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled || e.Handled)
        {
            return;
        }

        e.Handled = true;
        var forwarded = new System.Windows.Input.MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
        {
            RoutedEvent = UIElement.MouseWheelEvent,
            Source = sender
        };
        (RootScroll.Parent as UIElement)?.RaiseEvent(forwarded);
    }

    /// <summary>ซ่อนหัวกลุ่ม (ดู/ควบคุม/ตั้งค่า/อันตราย) ที่ไม่มีปุ่มให้เห็นเลยในโหมดนั้น ๆ (เช่นโหมดหลายเครื่องไม่มีกลุ่ม ดู/อันตราย)</summary>
    private void ApplyGroupVisibility()
    {
        GroupView.Visibility = _isBulk ? Visibility.Collapsed : Visibility.Visible;
        GroupDanger.Visibility = _isBulk ? Visibility.Collapsed : Visibility.Visible;
        // โหมดหลายเครื่องไม่มีกลุ่ม "ดู" ข้างบน - กลุ่มแรก (ควบคุม) ไม่ต้องเว้นบน 12px ไม่งั้นเป็นแถวว่างใต้หัวข้อของแผงข้าง
        GroupControl.Margin = _isBulk ? new Thickness(0) : new Thickness(0, 12, 0, 0);
        // กลุ่มตั้งค่าในโหมดหลายเครื่องเหลือแค่ปุ่มสลับกฎ - ยังต้องมีหัวกลุ่ม
    }

    /// <summary>
    /// Bulk mode - เปิดจากปุ่ม ACTIONS บนแถบคำสั่ง
    ///
    /// <paramref name="selectedClients"/> **ว่างได้** (2026-09-10): เดิม caller บังคับให้เลือกอย่างน้อย
    /// หนึ่งเครื่องก่อน ซึ่งแปลว่าจะสั่ง "ทุกเครื่อง" ต้องไปเลือกเครื่องที่ไม่ได้ตั้งใจจะสั่งก่อนหนึ่งเครื่อง
    /// ตอนนี้ถ้าไม่ได้เลือกอะไรเลย ตัวเลือก "เครื่องที่เลือกไว้" จะถูกปิดและบังคับเป็น "ทุกเครื่อง"
    /// (ไม่ปล่อยให้เลือกเป้าที่มี 0 เครื่องได้ ไม่งั้นกดสั่งแล้วเงียบ ไม่มีอะไรเกิดขึ้น)
    ///
    /// <paramref name="defaultToAll"/> เลือกว่าจะตั้งเป้าเริ่มต้นเป็นทุกเครื่องหรือเฉพาะที่เลือก -
    /// ปุ่ม "ACTIONS (ทุกเครื่อง)" กับ "ACTIONS (ที่เลือก)" เป็นแผงเดียวกัน ต่างกันแค่ตรงนี้
    /// </summary>
    public ActionPanelWindow(
        ApiClient apiClient,
        List<ClientMachineDto> selectedClients,
        List<ClientMachineDto> allClients,
        bool defaultToAll = false)
    {
        InitializeComponent();
        _apiClient = apiClient;
        _isBulk = true;
        _selectedClients = selectedClients;
        _allClients = allClients;

        DelaySecondsBox.Text = DefaultDelaySeconds.ToString();
        TargetPanel.Visibility = Visibility.Visible;
        ApplyToSelectedRadio.Content = $"เครื่องที่เลือกไว้ ({selectedClients.Count} เครื่อง)";
        ApplyToAllRadio.Content = $"ทุกเครื่อง ({allClients.Count} เครื่อง)";

        var targetAll = defaultToAll || selectedClients.Count == 0;
        ApplyToSelectedRadio.IsEnabled = selectedClients.Count > 0;
        ApplyToAllRadio.IsChecked = targetAll;
        ApplyToSelectedRadio.IsChecked = !targetAll;

        ApplyToSelectedRadio.Checked += (_, _) => RefreshHeader();
        ApplyToAllRadio.Checked += (_, _) => RefreshHeader();
        RefreshHeader();


        SettingsButton.Visibility = Visibility.Collapsed;
        ConfigRuleButton.Visibility = Visibility.Collapsed;
        DeleteButton.Visibility = Visibility.Collapsed;
        ViewScreenButton.Visibility = Visibility.Collapsed;
        ViewProcessesButton.Visibility = Visibility.Collapsed;
        PendingCommandsButton.Visibility = Visibility.Collapsed;
        // โหมดหมู่กลับสถานะของ "แต่ละเครื่อง" ตามค่าเดิมของเครื่องนั้น ๆ จึงบอกผลลัพธ์เดียวไม่ได้จริง ๆ
        // เขียนตามความจริงว่ามันสลับ แล้วอธิบายรายละเอียดใน ToolTip แทนที่จะตั้งชื่อที่ฟังดูชัดแต่ผิด
        ToggleButton.Content = "สลับเปิด/ปิดการบังคับใช้กฎ";
        ToggleButton.ToolTip = "กลับสถานะของแต่ละเครื่องจากค่าเดิมของเครื่องนั้น - "
            + "เครื่องที่เปิดอยู่จะถูกปิด เครื่องที่ปิดอยู่จะถูกเปิด";
        ApplyTailscaleVisibility();
        ApplyGroupVisibility();
    }

    private void RefreshHeader()
    {

        HeaderText.Text = ApplyToAllRadio.IsChecked == true
            ? $"สั่งกับทุกเครื่อง ({_allClients.Count} เครื่อง)"
            : $"สั่งกับเครื่องที่เลือก ({_selectedClients.Count} เครื่อง)";
    }

    /// <summary>
    /// UI-13: อัปเดตรายชื่อเครื่องที่เลือก/ทั้งหมดในที่เดิม (ตอนครูคลิกเพิ่ม-ลดเครื่อง หรือ auto-refresh สร้าง DTO
    /// ชุดใหม่) - ไม่สร้างแผงใหม่ จึงไม่เสีย focus / ค่าที่พิมพ์ค้างในช่องหน่วงเวลา / radio ที่ครูเลือกไว้
    /// </summary>
    public void UpdateSelection(List<ClientMachineDto> selectedClients, List<ClientMachineDto> allClients)
    {
        _selectedClients = selectedClients;
        _allClients = allClients;

        ApplyToSelectedRadio.Content = $"เครื่องที่เลือกไว้ ({selectedClients.Count} เครื่อง)";
        ApplyToAllRadio.Content = $"ทุกเครื่อง ({allClients.Count} เครื่อง)";
        ApplyToSelectedRadio.IsEnabled = selectedClients.Count > 0;
        if (selectedClients.Count == 0)
        {
            ApplyToAllRadio.IsChecked = true;
        }
        else if (TargetPanel.Visibility != Visibility.Visible)
        {
            // โหมดฝัง (ซ่อนตัวเลือกเป้าหมาย): เป้าหมายคือเครื่องที่เลือกเสมอ
            ApplyToSelectedRadio.IsChecked = true;
        }

        RefreshHeader();
    }

    /// <summary>UI-13: เคลียร์ผลของการสั่งครั้งก่อน (แผงเลือกหลายเครื่องคงเปิดค้างหลังสั่ง ต่างจากโหมดเดิมที่ปิดตัวเอง)</summary>
    public void ResetResult()
    {
        PendingReport = null;
        DataChanged = false;
        ViewScreenRequested = null;
        ViewProcessesRequested = null;
        ViewPendingCommandsRequested = null;
    }

    /// <summary>
    /// ซ่อนปุ่ม Tailscale ทั้งสี่ตัวถ้าผู้ใช้ไม่ได้เปิดไว้ใน Settings (ค่าเริ่มต้นคือซ่อน)
    ///
    /// เรียกจาก constructor **ทุกตัว** ไม่ว่าจะโหมด single-client หรือ bulk - โจทย์คือ "ถ้าปิดไว้
    /// ต้องไม่โผล่ในหน้า actions ทุกหน้า" ถ้าเรียกแค่ตัวใดตัวหนึ่งจะหลุดทันทีในอีกโหมด
    /// </summary>
    private void ApplyTailscaleVisibility()
    {
        var visibility = SettingsService.Current.Ui.ShowTailscaleActions
            ? Visibility.Visible
            : Visibility.Collapsed;

        // ซ่อนทั้ง Grid ที่ครอบอยู่ ไม่ใช่ซ่อนแค่ปุ่ม - ไม่งั้นจะเหลือช่องว่างสองแถวค้างไว้
        TailscaleLockRow.Visibility = visibility;
        TailscaleStatusRow.Visibility = visibility;
    }

    private List<ClientMachineDto> CurrentTargets =>
        _isBulk && ApplyToAllRadio.IsChecked == true ? _allClients : _selectedClients;

    private bool Confirm(string message, string title, string? confirmText = null, bool danger = false) =>
        ConfirmWindow.Show(message, title, Window.GetWindow(this), confirmText, danger);

    /// <summary>
    /// Toggle enforcement - เป็น action เดียวที่ใช้หน้า report แบบ "immediate" (BatchId = null)
    /// เพราะไม่ได้ผ่านระบบ command/ack เลย: มันคือ POST /api/clients/{id}/toggle ที่ Server
    /// แก้ DB ให้เสร็จในคำขอเดียว เครื่อง client จะรู้ตัวตอน poll รอบถัดไปเอง ไม่มี ack ราย
    /// เครื่องให้รอ ผลจึงเป็นที่สิ้นสุดทันทีที่ HTTP response กลับมา (ดู ActionReportRequest)
    /// </summary>
    private void ToggleButton_Click(object sender, RoutedEventArgs e)
    {
        var targets = CurrentTargets;

        if (_isBulk && !Confirm(
                $"จะกลับสถานะการบังคับใช้กฎของ {targets.Count} เครื่อง - เครื่องที่เปิดอยู่จะถูกปิด "
                + "และเครื่องที่ปิดอยู่จะถูกเปิด",
                "สลับการบังคับใช้กฎ", "สลับสถานะ"))
        {
            return;
        }

        DataChanged = true;

        // จับคู่ ClientGuid → Id ไว้ก่อน เพราะ ToggleClientAsync ใช้ Id (int) ไม่ใช่ ClientGuid
        var idByGuid = targets.ToDictionary(c => c.ClientGuid, c => c.Id);

        OpenReportFor("Toggle Enforcement", targets, batchId: null, async row =>
        {
            var success = await _apiClient.ToggleClientAsync(idByGuid[row.ClientGuid]);

            return success
                ? (true, "เปลี่ยนสถานะ enforcement แล้ว (เครื่องจะรับค่าใหม่ตอน poll รอบถัดไป)")
                : (false, "Server ปฏิเสธคำขอ toggle");
        });
    }

    /// <summary>
    /// สร้าง ActionReportRequest แล้วปิด panel นี้ทันที - DashboardWindow จะเปิดหน้า report ต่อ
    /// ใช้ร่วมกันทุก action ที่มีหน้ารายงานผล (Toggle/Lock/Unlock/Shutdown/Restart) เป็น pattern กลาง
    /// </summary>
    private void OpenReportFor(
        string actionLabel,
        List<ClientMachineDto> targets,
        string? batchId,
        Func<ActionReportRow, Task<(bool Ok, string? Message)>> sendAsync)
    {
        PendingReport = new ActionReportRequest
        {
            ActionLabel = actionLabel,
            BatchId = batchId,
            SendAsync = sendAsync,
            Rows = targets
                .Select(c => new ActionReportRow { ClientGuid = c.ClientGuid, MachineName = c.MachineName })
                .ToList()
        };

        Closed?.Invoke();
    }

    /// <summary>
    /// UI-3c (2026-11-03): panel นี้ครอง SidePanelHost อยู่แล้ว - เปิด ClientSettingsWindow ผ่าน
    /// DialogHost ของ MainWindow แทน (ลอยทับแผงนี้ได้ ดู docs/architecture.md หัวข้อ "UI-3a")
    /// owner ที่ไม่ใช่ MainWindow (เช่น harness --dialog=action-panel) ไม่มี DialogHost ให้ใช้ -
    /// ข้ามไปเงียบๆ (เหมือนเดิมที่ปุ่มนี้ไม่ทำอะไรถ้า owner เป็น null)
    /// </summary>
    private async void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_singleClient is null || Window.GetWindow(this) is not MainWindow mainWindow)
        {
            return;
        }

        var content = new ClientSettingsWindow(_apiClient, _singleClient) { Width = 360 }; // UI-11: root ไม่มี Width แล้ว
        content.ResultChosen += result => mainWindow.DialogHost.CloseTop(result);
        var saved = await mainWindow.DialogHost.ShowAsync<bool>(content);

        if (saved == true)
        {
            DataChanged = true;
            StatusText.Text = "บันทึก Settings สำเร็จ";
        }
    }

    private async void ConfigRuleButton_Click(object sender, RoutedEventArgs e)
    {
        if (_singleClient is null || Window.GetWindow(this) is not MainWindow mainWindow)
        {
            return;
        }

        var content = new RuleOverridesWindow(_apiClient, _singleClient);
        content.CloseRequested += () => mainWindow.DialogHost.CloseTop(true);
        var closed = await mainWindow.DialogHost.ShowAsync<bool>(content);

        if (closed == true)
        {
            DataChanged = true;
            StatusText.Text = "อัปเดต Rule override สำเร็จ";
        }
    }

    /// <summary>ปิด panel แล้วส่งสัญญาณกลับ DashboardWindow ให้เปิด Live View เต็มจอของเครื่องนี้ (ดู ViewScreenRequested)</summary>
    private void ViewScreenButton_Click(object sender, RoutedEventArgs e)
    {
        if (_singleClient is null)
        {
            return;
        }

        ViewScreenRequested = _singleClient;
        Closed?.Invoke();
    }

    private void ForceLogoutButton_Click(object sender, RoutedEventArgs e)
    {
        if (_singleClient is not null)
        {
            ForceLogoutRequested?.Invoke(_singleClient);
        }
    }

    /// <summary>ปิด panel แล้วส่งสัญญาณกลับ DashboardWindow ให้เปิดหน้าต่าง running processes สำหรับเครื่องนี้ (ดู ViewProcessesRequested)</summary>
    private void ViewProcessesButton_Click(object sender, RoutedEventArgs e)
    {
        if (_singleClient is null)
        {
            return;
        }

        ViewProcessesRequested = _singleClient;
        Closed?.Invoke();
    }

    /// <summary>ปิด panel แล้วส่งสัญญาณกลับ DashboardWindow ให้เปิดหน้าต่าง pending commands สำหรับเครื่องนี้ (ดู ViewPendingCommandsRequested)</summary>
    private void PendingCommandsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_singleClient is null)
        {
            return;
        }

        ViewPendingCommandsRequested = _singleClient;
        Closed?.Invoke();
    }

    // Lock ไม่ต้อง confirm (ทำคืนง่าย - ครูกด Unlock จาก panel นี้ได้ทันที)
    //
    // WP3-5 (2026-10-31): เพิ่มกล่องข้อความทับเฉพาะครั้งก่อนส่งคำสั่ง ตรงตาม wireframe
    // docs/wireframes/con-dialogs.dc.html dialog "ล็อกหน้าจอ" - **ยังไม่มีผลจริงที่เครื่องนักเรียน**
    // จนกว่า WP3-3 จะแก้ Agent/AgentTray ให้รองรับ: ตอนนี้ CommandProcessor.HandleShowLockScreenAsync
    // (Agent) ไม่อ่าน payload เลย (ไม่มีพารามิเตอร์ payloadJson ด้วยซ้ำ) และ AgentTrayNotifier.
    // SendShowLockScreenAsync ไม่มีช่องส่งข้อความไปด้วย ส่ง { message } ไปล่วงหน้าตรงนี้ไว้ก่อน
    // (forward-compatible) เพื่อให้ WP3-3 ไม่ต้องย้อนมาแก้ฝั่ง Console อีก - ห้ามแก้ Agent/AgentTray
    // ในงานนี้ (เป็นขอบเขตของ WP3-3) ดูรายงาน WP3-5 สำหรับรายละเอียด
    private async void LockButton_Click(object sender, RoutedEventArgs e)
    {
        // UI-3b/3c (2026-11-03): LockScreenMessageWindow กลายเป็น UserControl แล้ว (UI-3b) และ
        // ActionPanelWindow เองก็กลายเป็น UserControl ที่ฝังใน SidePanelHost ของ MainWindow แล้ว
        // (UI-3c) - Window.GetWindow(this) จึงแก้ไปที่ MainWindow เสมอ ShowViaHost เลยเดินสาย
        // DialogHost จริงได้โดยตรง ไม่ต้องใช้ fallback Window ลอยอีกต่อไป
        var dialog = new LockScreenMessageWindow();
        if (await LockScreenMessageWindow.ShowViaHost(Window.GetWindow(this), dialog))
        {
            SendToTargets("LockWorkstation", new { message = dialog.Message }, "Lock Workstation");
        }
    }

    private void UnlockButton_Click(object sender, RoutedEventArgs e) =>
        SendToTargets("UnlockWorkstation", null, "Unlock Workstation");

    private void RestartButton_Click(object sender, RoutedEventArgs e) => SendPowerAction("Restart");
    private void ShutdownButton_Click(object sender, RoutedEventArgs e) => SendPowerAction("Shutdown");

    // Tailscale lock/unlock - เหมือน Lock/Unlock Workstation ด้านบนทุกประการ (ไม่ต้อง confirm, ทำคืนง่าย)
    // แค่คนละ commandType/payload - ดู CommandProcessor.HandleSetTailscaleLockdownAsync
    private void TailscaleLockButton_Click(object sender, RoutedEventArgs e) =>
        SendToTargets("SetTailscaleLockdown", new { locked = true }, "Tailscale Lock");

    private void TailscaleUnlockButton_Click(object sender, RoutedEventArgs e) =>
        SendToTargets("SetTailscaleLockdown", new { locked = false }, "Tailscale Unlock");

    /// <summary>
    /// on-demand เท่านั้น (ไม่มี badge ถาวรบน dashboard - ตัดสินใจร่วมกับ user 2026-08-25) เปิด
    /// ActionReportWindow แสดงผล 1 บรรทัดต่อเครื่องเหมือน action อื่นๆ ทุกประการ - message ที่ Agent
    /// ส่งกลับ (ดู CommandProcessor.HandleGetTailscaleStatusAsync) มีทั้งล็อกอยู่ไหม/ติดตั้งหรือยัง/tailnet IP
    /// </summary>
    private void TailscaleStatusButton_Click(object sender, RoutedEventArgs e) =>
        SendToTargets("GetTailscaleStatus", null, "Tailscale Status");

    /// <summary>
    /// เก็บ authkey จาก TailscaleLoginWindow ครั้งเดียว (โมเดลตาม BroadcastMessageWindow) แล้วส่งไปยัง
    /// ทุกเครื่องใน target ปัจจุบัน - รองรับกรณี authkey เดียวกันใช้ enroll ได้หลายเครื่องพร้อมกัน (เช่น
    /// reusable/tagged key จาก Tailscale admin console สำหรับทั้ง lab)
    /// </summary>
    private void TailscaleLoginButton_Click(object sender, RoutedEventArgs e)
    {
        var loginWindow = new TailscaleLoginWindow { Owner = Window.GetWindow(this) };
        if (loginWindow.ShowDialog() == true)
        {
            SendToTargets("RunTailscaleLogin", new { authKey = loginWindow.AuthKey }, "Tailscale Login");
        }
    }

    /// <summary>
    /// กันพิมพ์อย่างอื่นนอกจากตัวเลขลงช่องหน่วงเวลาตั้งแต่แรก (ชั้นที่ 1 ของ 3 ชั้น:
    /// input filter → TryResolveDelaySeconds ตอนกดปุ่ม → clamp ซ้ำฝั่ง Agent)
    /// ยังต้องมีชั้นที่ 2 อยู่ดีเพราะ paste (Ctrl+V) ไม่ผ่าน PreviewTextInput
    /// </summary>
    private void DelaySecondsBox_PreviewTextInput(object sender, System.Windows.Input.TextCompositionEventArgs e)
    {
        e.Handled = !e.Text.All(char.IsAsciiDigit);
    }

    /// <summary>
    /// อ่านค่าหน่วงเวลาจากช่องกรอก - คืน null ถ้าค่าใช้ไม่ได้จริงๆ (caller ต้องยกเลิก action ทันที
    /// ห้ามส่ง command ต่อ) ถ้าอยู่นอกช่วง 1-120 จะ "บีบ" ให้อยู่ในช่วงแล้วเขียนค่าที่บีบแล้ว
    /// กลับลงช่องให้ user เห็นด้วย (ไม่ใช่บีบเงียบๆ แล้วส่งค่าที่ user ไม่ได้ตั้งใจ)
    ///
    /// ตัดสินใจแยก 2 กรณีต่างกันโดยตั้งใจ:
    /// - กรอกไม่ใช่ตัวเลข/ว่าง = "ไม่รู้ว่าครูตั้งใจอะไร" → ยกเลิก ให้แก้ก่อน (fail-safe)
    /// - กรอกตัวเลขแต่นอกช่วง = "รู้ว่าครูตั้งใจอะไร แค่เกินขอบ" → บีบเข้าขอบ + แจ้งให้เห็น
    /// </summary>
    private int? TryResolveDelaySeconds()
    {
        var raw = DelaySecondsBox.Text.Trim();

        if (!int.TryParse(raw, out var seconds))
        {
            System.Windows.MessageBox.Show(
                $"กรุณากรอกเวลาหน่วงเป็นตัวเลขระหว่าง {MinDelaySeconds} ถึง {MaxDelaySeconds} วินาที\n\n" +
                $"ค่าที่กรอกไว้ตอนนี้: '{raw}'",
                "เวลาหน่วงไม่ถูกต้อง", MessageBoxButton.OK, MessageBoxImage.Warning);

            DelaySecondsBox.Focus();
            DelaySecondsBox.SelectAll();
            return null;
        }

        var clamped = Math.Clamp(seconds, MinDelaySeconds, MaxDelaySeconds);

        if (clamped != seconds)
        {
            DelaySecondsBox.Text = clamped.ToString();

            System.Windows.MessageBox.Show(
                $"เวลาหน่วงต้องอยู่ระหว่าง {MinDelaySeconds} ถึง {MaxDelaySeconds} วินาที\n\n" +
                $"ค่าที่กรอก ({seconds}) ถูกปรับเป็น {clamped} วินาทีให้แล้ว กรุณากดปุ่มอีกครั้งเพื่อยืนยัน",
                "ปรับเวลาหน่วงให้อยู่ในช่วงที่รองรับ", MessageBoxButton.OK, MessageBoxImage.Warning);

            // คืน null โดยตั้งใจ - บังคับให้ครูกดยืนยันอีกครั้งหลังเห็นค่าที่ถูกปรับแล้ว
            // (ไม่ส่งค่าที่ครูไม่ได้พิมพ์เองออกไปดับเครื่องนักเรียนทันทีในคลิกเดียว)
            return null;
        }

        return clamped;
    }

    /// <summary>Shutdown/Restart - ต้อง confirm เสมอ (destructive, ทำคืนไม่ได้ทันที ต่างจาก Lock/Toggle)</summary>
    private void SendPowerAction(string commandType)
    {
        var targets = CurrentTargets;

        var delaySeconds = TryResolveDelaySeconds();
        if (delaySeconds is null)
        {
            return; // ค่าใช้ไม่ได้ - ไม่ปล่อยให้หลุดไปถึง command เด็ดขาด
        }

        if (!Confirm(
            $"ยืนยัน {commandType} เครื่อง {targets.Count} เครื่อง?\n\n" +
            $"แต่ละเครื่องจะเตือน user ล่วงหน้า {delaySeconds} วินาทีก่อนดำเนินการจริง การกระทำนี้ย้อนกลับไม่ได้ทันที",
            $"ยืนยัน {commandType} {targets.Count} เครื่อง",
            danger: true))
        {
            return;
        }

        SendToTargets(commandType, new { delaySeconds = delaySeconds.Value }, commandType);
    }

    /// <summary>
    /// action ที่ผ่านระบบ command/ack จริง (Lock/Unlock/Shutdown/Restart) - สร้าง BatchId ใหม่
    /// ต่อการกด 1 ครั้ง ผูกทุกเครื่องในชุดนั้นไว้ด้วยกัน แล้วเปิดหน้า report ให้ครูดูผลราย
    /// เครื่องแบบ real-time (ตัวหน้า report เป็นคนยิงคำสั่งจริง ไม่ใช่ที่นี่ - ดู ActionReportRequest)
    /// </summary>
    private void SendToTargets(string commandType, object? payload, string actionLabel)
    {
        var targets = CurrentTargets;
        var batchId = Guid.NewGuid().ToString("N");

        OpenReportFor(actionLabel, targets, batchId, async row =>
        {
            var (commandId, error) = await _apiClient.SendCommandTrackedAsync(
                row.ClientGuid, commandType, payload, batchId);

            if (commandId is null)
            {
                return (false, error);
            }

            // ต้องเซ็ตก่อน return - หน้า report ใช้ CommandId จับคู่ผลที่เข้ามาทาง SignalR
            row.CommandId = commandId;
            return (true, null);
        });
    }

    private async void DeleteButton_Click(object sender, RoutedEventArgs e)
    {
        if (_singleClient is null)
        {
            return;
        }

        if (!Confirm($"ยืนยันการลบเครื่อง '{_singleClient.MachineName}'? การกระทำนี้ย้อนกลับไม่ได้", "ยืนยันการลบ", danger: true))
        {
            return;
        }

        var success = await _apiClient.DeleteClientAsync(_singleClient.Id);
        StatusText.Text = success ? "ลบเครื่องสำเร็จ" : "ลบเครื่องไม่สำเร็จ";

        if (success)
        {
            DataChanged = true;
            Closed?.Invoke();
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {

        Closed?.Invoke();
    }
}
