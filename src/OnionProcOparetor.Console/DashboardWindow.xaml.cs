using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OnionProcOparetor.Console.Models;
using OnionProcOparetor.Console.Services;
using OnionProcOparetor.UI.Controls;
using OnionProcOparetor.UI.Services;

namespace OnionProcOparetor.Console;

/// <summary>
/// UI-2 (2026-11-03): เดิมเป็น Window แยกที่เปิดทับ MainWindow (login) ตอน login สำเร็จ - เปลี่ยนเป็น
/// UserControl ฝังอยู่ใน MainWindow เดียวกันแทน เพื่อให้ "ล็อกอิน -> หน้าหลัก -> logout" เป็นหน้าต่าง
/// เดียวกันทั้งหมด (HWND เดียวตลอด process) ตามที่ roadmap WP UI-2 สั่ง
///
/// ผลคือ 3 กลุ่มที่เคยพึ่ง "ตัวเองเป็น Window" ตรงๆ ต้องย้ายออกไปให้ host (MainWindow) จัดการแทน:
/// 1. `Owner = Window.GetWindow(this)` ของ dialog ลูกทุกบาน (ActionPanelWindow ฯลฯ) -> `Owner = Window.GetWindow(this)`
///    (หา Window บรรพบุรุษจริงใน visual tree ตอนนั้น คือ MainWindow เสมอ)
/// 2. `Closing += ...` ที่กัน Alt+F4 ปิดโปรแกรมตอนยังอยู่ใน fullscreen live-view -> เปลี่ยนเป็น method
///    `CanCloseHost()` ให้ MainWindow เรียกจาก Window.Closing ของตัวเองตอนแน่ใจว่า Dashboard view
///    กำลังแสดงอยู่จริง (ดู MainWindow.xaml.cs)
/// 3. `Closed += ...` ที่ cleanup timer/SignalR -> เปลี่ยนเป็น method async `ShutdownAsync()` เรียกจาก
///    MainWindow ตอนจะปิดโปรแกรมจริง หรือตอน logout (สร้าง DashboardWindow ใหม่รอบถัดไปที่ login สำเร็จ)
/// </summary>
public partial class DashboardWindow : UserControl
{
    private static readonly TimeSpan VncSessionReadyTimeout = TimeSpan.FromSeconds(15);

    private readonly ApiClient _apiClient;

    /// <summary>UI-5 (2026-11-04): host window จริง (MainWindow) - เก็บไว้เฉพาะเพื่อ subscribe/unsubscribe StateChanged (ดู OnHostWindowStateChanged) ไม่ได้ใช้แทน Window.GetWindow(this) ที่จุดอื่น</summary>
    private MainWindow? _hostWindow;
    private readonly DispatcherTimer _autoRefreshTimer;
    private readonly LabHubClient _labHubClient = new();

    /// <summary>คิวยกมือล่าสุด (WP4-2, 2026-11-01) - โหลดครั้งแรกใน LoadAllDataAsync แล้วอัปเดตผ่าน SignalR "RaiseHandQueueChanged" (push คิวทั้งก้อนเสมอ ไม่ใช่ diff)</summary>
    private List<RaiseHandQueueEntryDto> _raiseHandQueue = new();

    // ==================== P2-C2: สถานะแถบคำสั่งลอย/โหมดของ Live View เต็มจอ ====================
    // (ตัด Screen View แล้ว - ดูจอเครื่องเดียวใช้ Live View เต็มจอแทน) ทุก field แตะจาก UI thread เท่านั้น
    /// <summary>true = ส่งเมาส์/คีย์บอร์ดของครูไปเครื่องนักเรียน (ปุ่ม "ควบคุม (VNC)") - เริ่มปิดทุกครั้งที่เข้าเต็มจอ
    /// (ดูอย่างเดียว) กันคลิกพลาดไปโดนเครื่องนักเรียน · ปิดอยู่ Esc = ออกจากเต็มจอ</summary>
    private bool _fullscreenControlEnabled;

    /// <summary>true = ภาพนิ่ง (หยุดเขียนเฟรมใหม่ลงภาพเต็มจอ - session ยังต่ออยู่)</summary>
    private bool _fullscreenFrozen;

    /// <summary>จับเวลา 3 วิ: เมาส์ไม่ขยับ = แถบคำสั่งลอยจางหาย</summary>
    private System.Windows.Threading.DispatcherTimer? _fullscreenBarTimer;

    /// <summary>แท็บที่ครูอยู่ก่อนกด "ดูหน้าจอเครื่องนี้" (เช่น Clients) - ออกจากเต็มจอแล้วกลับไปแท็บนั้น</summary>
    private TabItem? _fullscreenReturnTab;

    // ==================== Step 4f: Live View grid (LIVE VIEW tab) ====================
    // pool แยกต่างหากจาก Step 4d โดยตั้งใจ (ไม่ migrate SCREEN VIEW tab มาใช้ pool นี้ - เก็บของเดิมไว้
    // ทำงานเหมือนเดิมทุกประการ ลดความเสี่ยง regression) เหมือน Step 4d ทุก field ตรงนี้แตะจาก UI thread
    // เท่านั้น (background thread ของแต่ละ handle เขียนกลับผ่าน Dispatcher.Invoke เสมอ)
    private readonly VncSessionPool _liveViewPool;
    private readonly Dictionary<string, LiveViewCell> _liveViewCells = new();

    // ไม่ null = เครื่องนี้กำลังแสดง full-screen overlay อยู่ (ดู ExpandLiveViewCell/BackToGridButton_Click)
    // - session อื่นใน grid ยังรันเบื้องหลังต่อปกติ แค่ถูกโอเวอร์เลย์บังไว้เฉยๆ ไม่ pause/reconnect
    private string? _liveViewFullscreenClientGuid;
    private WriteableBitmap? _liveViewFullscreenBitmap;
    private VncViewMode? _liveViewFullscreenBitmapMode;

    // Toggle target input (block/unblock physical keyboard/mouse บนเครื่อง target ระหว่าง fullscreen -
    // ดู ToggleTargetInputButton_Click) - default false (ไม่บล็อก) เสมอทุกครั้งที่เข้า fullscreen ใหม่
    // (ดู ExpandLiveViewCell) และต้องคืนเป็น false ทุกครั้งที่ออกจาก fullscreen ไม่ว่าทางไหน (ดู
    // ReleaseFullscreenInputState) กัน state ค้าง "บล็อกอยู่" ข้าม session ผิดเครื่อง
    private bool _targetInputBlocked;

    // ==================== Step 4h: Live View full-screen input capture ====================
    // ปุ่มเมาส์ที่กำลังกดค้างอยู่บน target (ผ่าน overlay นี้) - null = ไม่มีปุ่มไหนค้าง ใช้สอง field นี้คู่กัน
    // ตอนต้อง force-release ปุ่มถ้าออกจาก fullscreen (กด BACK TO GRID/ปิด tab/ปิด window) กลางที่ยังลากอยู่
    // พอดี (ดู ReleaseFullscreenInputState) - ไม่งั้น target จะค้างคิดว่าปุ่มยังกดอยู่ตลอดไป (stuck
    // mouse-down) เพราะไม่มีทางส่ง MouseUp event ทีหลังได้อีกแล้วหลังออกจาก fullscreen ไปแล้ว
    private VncMouseButton? _fullscreenMouseButtonDown;
    private ushort _fullscreenLastMouseX;
    private ushort _fullscreenLastMouseY;

    // throttle MouseMove ไม่ให้เกิน ~60 event/วิ (กัน network flood - WPF ยิง MouseMove ถี่กว่านี้มากทุก
    // pixel ที่ขยับ) ไม่ throttle MouseDown/MouseUp/Wheel เลย (ต้องส่งทุกครั้งแม่นยำ - พลาดแม้แค่ครั้งเดียว
    // = คลิกหาย/ปุ่มค้าง)
    private DateTime _fullscreenLastMouseMoveSentAt = DateTime.MinValue;
    private static readonly TimeSpan FullscreenMouseMoveMinInterval = TimeSpan.FromSeconds(1.0 / 60);

    /// <summary>หน่วยมาตรฐานของ Win32 WM_MOUSEWHEEL (WHEEL_DELTA) - WPF MouseWheelEventArgs.Delta ใช้หน่วยเดียวกัน (1 "notch" ของล้อเมาส์ = ±120)</summary>
    private const int WheelDeltaPerNotch = 120;

    private sealed class LiveViewCell
    {
        public required Border Border { get; init; }
        public required Image Image { get; init; }
        public required TextBlock StatusOverlayText { get; init; }
        public required ClientMachineDto Client { get; set; }
        public WriteableBitmap? Bitmap { get; set; }
        public VncViewMode? BitmapMode { get; set; }
        public VncSessionHandle? Handle { get; set; }

        // ==================== UI-5 (2026-11-04): ป้าย/ปุ่ม/overlay เพิ่มเติมของแต่ละ cell ====================
        public required TextBlock TitleText { get; init; }
        public required Border HandBadge { get; init; }
        public required Border ExamBadge { get; init; }
        public required Border OfflineOverlay { get; init; }
        public required Border SelectionOverlay { get; init; }
        public required StackPanel HoverPanel { get; init; }
    }

    // ==================== UI-5 (2026-11-04): Live View ใหม่ - เลือกห้องแล้วเห็นทุกเครื่องทันที ====================
    // P1-C: แล็บมีห้องเดียว - ไม่มีตัวเลือกห้องในแท็บ Live View แล้ว (แสดงทุกเครื่อง)
    private bool _liveViewFilterHand;
    private bool _liveViewFilterOnline;
    private bool _liveViewFilterEvent;

    /// <summary>เครื่องที่ครูเลือกไว้ด้วย Ctrl+คลิกใน grid (ไม่เกี่ยวกับ _liveViewFullscreenClientGuid เลย) - ใช้สั่งพร้อมกันผ่าน ActionPanelWindow bulk mode เดิม</summary>
    private readonly HashSet<string> _liveViewSelectedGuids = new();

    /// <summary>เวลาล่าสุดที่ "มีเหตุการณ์" ต่อเครื่อง (คีย์ = MachineName ตัวพิมพ์ไม่สน) - รวมจาก 3 แหล่งเดียวกับ DashboardHomePage.BuildRecentEventsAsync (ดู RefreshLiveViewRecentEventsAsync) ใช้ตัดสินขอบแดง/ตัวกรอง "มีเหตุการณ์"</summary>
    private readonly Dictionary<string, DateTime> _liveViewRecentEventAt = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan LiveViewRecentEventWindow = TimeSpan.FromMinutes(5);

    /// <summary>ClientGuid ของเครื่องที่อยู่ในรอบสอบที่ยังไม่จบ (M1-4) - เติมจาก LoadAllDataAsync ใช้โชว์ badge "สอบ" บน cell</summary>
    private HashSet<string> _liveViewExamClientGuids = new();

#if DEBUG
    /// <summary>
    /// โหมดตรวจงาน UI (App.OnStartup, --ui-preview) มีเฉพาะ build แบบ Debug - publish-all.ps1 ใช้
    /// -c Release เสมอ จึงไม่มีอยู่จริงในของที่ส่งขึ้นเครื่องครู
    /// </summary>
    public bool PreviewMode { get; set; }

    /// <summary>ชื่อแท็บที่จะเลือกไว้ตอนเปิดในโหมดตรวจ UI (ตรงกับ TabItem.Header เช่น "Rules")</summary>
    public string? PreviewTab { get; set; }

    /// <summary>เลือกแถวแรกไว้ไหมตอนเปิดในโหมดตรวจ UI - ใช้เทียบภาพ "เลือก/ไม่เลือก" ว่าตารางขยับไหม</summary>
    public bool PreviewSelectFirst { get; set; }

    /// <summary>UI-13 (--select-count=N): เลือกแถวแรก N แถว - ตรวจแผงคำสั่งหมู่ "เลือก N เครื่อง"</summary>
    public int PreviewSelectCount { get; set; }

    /// <summary>ตั้ง gate ทั้งห้องเป็นปิดในโหมดตรวจ UI เพื่อให้แถบเตือนโผล่ขึ้นมาให้ดู</summary>
    public bool PreviewGlobalOff { get; set; }

    /// <summary>เปิด overlay ดูจอเต็มจอค้างไว้ในโหมดตรวจ UI - ปกติเข้าถึงได้เฉพาะตอนมี VNC session จริง</summary>
    public bool PreviewFullscreen { get; set; }

    /// <summary>ใส่ toast ตัวอย่างครบ 3 ชนิด (สำเร็จ+ลิงก์ / ข้อมูล / error) เพื่อตรวจหน้าตา (--toasts)</summary>
    public bool PreviewToasts { get; set; }

    /// <summary>ใส่ประกาศ "Server หลุด" + "การอัปเดตสดหลุด" เพิ่ม เพื่อตรวจแถบหัวกับปุ่ม +N (--announce)</summary>
    public bool PreviewAnnouncements { get; set; }
    /// <summary>P2-C1: --logs-sample ใส่ log/audit ตัวอย่างให้ตาราง Logs (ตรวจ SplitPane + เวลาไทย)</summary>
    public bool PreviewLogsSample { get; set; }

    /// <summary>เลือกแถวแรกแล้วหุบแผงข้อมูลเครื่องเหลือแถบแคบ (--inspector-collapsed)</summary>
    public bool PreviewInspectorCollapsed { get; set; }

    /// <summary>
    /// orchestrator review 2026-11-04: --subview=&lt;ชื่อ&gt; เปิด sub-view หนึ่งใน SidePanel ทับ
    /// ClientInspector ปกติ (ต้องใช้คู่กับ --select --tab=Clients) ตอนนี้รองรับแค่ "client-settings"
    /// (ตามที่ orchestrator ขอภาพ "inspector + ClientSettings sub-view") - ชื่ออื่นไม่ตรงจะถูกข้ามเงียบๆ
    /// </summary>
    public string? PreviewSubView { get; set; }

    /// <summary>
    /// orchestrator review 2026-11-04: --dialog-preview=&lt;ชื่อ&gt; เปิด dialog หนึ่งผ่าน DialogHost จริง
    /// ของ MainWindow (พื้นมืดทับ) ต่างจาก --dialog= เดิมที่ห่อด้วย Window เปล่าๆ ไม่ผ่าน DialogHost จริง
    /// เลย - ใช้ตรวจว่า dialog ลอยถูกต้องซ้อนบน Dashboard ทั้งธีมสว่าง/มืด รองรับแค่ "broadcast" ตอนนี้
    /// </summary>
    public string? PreviewDialog { get; set; }

    /// <summary>
    /// กาง sidebar โดยไม่บันทึก (--sidebar-expanded) - ค่าย่อ/กางอ่านจาก console-settings.json ตัวจริงที่ใช้
    /// ร่วมกับ Console บนเครื่องนี้ จะถ่ายภาพหัวข้อกลุ่มของ sidebar ก็ต้องไม่ไปแก้ค่าที่ผู้ใช้ตั้งไว้
    /// </summary>
    public bool PreviewSidebarExpanded { get; set; }

    /// <summary>UI-13: หด sidebar โดยไม่บันทึก (--sidebar-collapsed) - ตรวจแถวผู้ใช้/ออกจากระบบตอนเหลือแต่ไอคอน</summary>
    public bool PreviewSidebarCollapsed { get; set; }

    /// <summary>
    /// WP4b (2026-10-30, --users-sample): ใส่ข้อมูลปลอมลงแท็บ "ผู้ใช้" (username/ชื่อที่แสดง/Role/
    /// built-in ผสมกัน) เพื่อถ่ายภาพคอลัมน์และปุ่มใหม่ (แก้ชื่อที่แสดง/เปลี่ยน Role) ตอนตรวจงาน UI -
    /// ปกติ SeedPreviewData ปล่อยแท็บนี้ว่างไว้โดยตั้งใจ (ดู comment ใน SeedPreviewData) เพื่อให้เห็น
    /// empty state ของจริง ธงนี้จึงเป็น opt-in แยกต่างหาก ไม่กระทบการตรวจ empty state เดิม
    /// </summary>
    public bool PreviewUsers { get; set; }

    /// <summary>
    /// WP4b (2026-10-30, --as-teacher): จำลองมุมมอง Teacher โดยไม่ต้อง login จริง (ApiClient ตอน
    /// PreviewMode ไม่ได้ login เลย จึง Role เป็น "Admin" ค่า default เสมอ - ตั้ง flag นี้แทนเพื่อถ่ายภาพ
    /// ว่าแท็บ "ผู้ใช้" ถูกซ่อนจริงสำหรับ Teacher ตามที่ ApplyRolePermissions ทำกับ login จริง)
    /// </summary>
    public bool PreviewAsTeacher { get; set; }

    /// <summary>
    /// WP4-2 (2026-11-01, --raisehand-sample): ใส่คิวยกมือตัวอย่าง 3 รายการลงแท็บ "คิวยกมือ" + ไฮไลต์
    /// แถวที่เกี่ยวข้องใน ClientsGrid ตามตัวอย่างใน docs/wireframes/tc-raisehand.dc.html (renderVals)
    /// - opt-in แยกต่างหากเหมือน PreviewUsers เพื่อให้ยังเห็น empty state ของจริงได้ถ้าไม่ใส่ธงนี้
    /// </summary>
    public bool PreviewRaiseHand { get; set; }

    /// <summary>
    /// UI-5 (2026-11-04, --liveview-sample): เครื่อง dev ไม่มี VNC ของนักเรียนจริงเลย - ธงนี้แทนที่
    /// _allClients ด้วยเครื่องสมมติ ~24 เครื่อง (2 ห้อง ผสมสถานะออนไลน์/ออฟไลน์/ยกมือ/โหมดสอบ/มีเหตุการณ์)
    /// แล้วให้ AddCellToGrid ใช้ CreateLiveViewPreviewBitmap แทนการต่อ VncSessionPool จริง (ดู
    /// comment ที่ AddCellToGrid) opt-in แยกเหมือน PreviewRaiseHand/PreviewUsers เพื่อไม่กระทบการตรวจ
    /// empty state ของแท็บ Live View ปกติ (5 เครื่องเดิมจาก _allClients ด้านล่าง)
    /// </summary>
    public bool PreviewLiveView { get; set; }

    /// <summary>บังคับ hover panel (ปุ่มล็อก/ข้อความ) ของ cell แรกให้โชว์ค้างไว้ (--liveview-hover) เพราะ --shot ไม่ได้ขยับเมาส์จริง</summary>
    public bool PreviewLiveViewHover { get; set; }

    /// <summary>บังคับเลือก cell แรก 2 ช่องแบบ multi-select (--liveview-select) จำลองผล Ctrl+คลิก โดยไม่ต้องขับเมาส์จริง</summary>
    public bool PreviewLiveViewSelect { get; set; }

    /// <summary>ตั้งค่าตัวกรองเริ่มต้นของแท็บ Live View ตรงๆ (--liveview-filter=hand|online|event) สำหรับถ่ายภาพแต่ละตัวกรองแยกกัน</summary>
    public string? PreviewLiveViewFilter { get; set; }

    /// <summary>ตั้งขนาดภาพย่อเริ่มต้นตรงๆ (--liveview-size=NNN) สำหรับถ่ายภาพปลายสไลเดอร์ (ต่ำสุด/สูงสุด) โดยไม่ต้องลากสไลเดอร์จริง</summary>
    public int? PreviewLiveViewSize { get; set; }

    /// <summary>
    /// ใส่ข้อมูลปลอมลงตารางเพื่อให้เห็น badge / การ์ดตัวเลข / แถบเลือก ตอนตรวจงาน UI โดยไม่ต้อง
    /// login เข้า Server ตัวจริงที่รันอยู่บนเครื่อง dev เครื่องนี้ - ค่าถูกเลือกให้ครบทุกสถานะที่
    /// UI ต้องรับมือ (ออนไลน์/ออฟไลน์, กฎทำงาน/ไม่ทำงาน, ต่อผ่าน LAN/Tailscale) ไม่ใช่แค่แถวสวย ๆ
    /// </summary>
    private void SeedPreviewData()
    {
        var now = DateTime.UtcNow;

        // UI-4 (2026-11-04): หน้าแรก - seed ข้อมูลตัวอย่างแทนที่จะยิง ApiClient จริง (ยังไม่ login ใน
        // โหมดตรวจ UI) ดู DashboardHomePage.ApplyPreviewSampleData (ตั้ง PreviewMode=true ในตัวด้วย กัน
        // RefreshAsync ที่อาจทำงานไปก่อนหน้านี้แล้วจาก IsVisibleChanged ยิง API ซ้ำ)
        HomePage.ApplyPreviewSampleData();

        // WP4b (2026-10-30, --as-teacher) - ดู PreviewAsTeacher: ApiClient ตอน preview ไม่ได้ login
        // จริง จึง IsAdmin เป็น true เสมอ (ค่า default ของ ApiClient.Role) override ที่นี่ตรงๆ แทน
        // M0-3: เมนูตามบทบาท/โมดูลของโหมดตรวจ UI (--as-teacher / --as-role= / --modules-off=)
        if (!string.IsNullOrEmpty(PreviewModulesOff))
        {
            var off = new HashSet<string>(PreviewModulesOff.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.OrdinalIgnoreCase);
            _enabledModules = new HashSet<string>(new[] { "website", "signin", "teaching" }.Where(k => !off.Contains(k)), StringComparer.OrdinalIgnoreCase);
        }
        ApplyNavMenu();
        _globalState = new GlobalStateDto { IsEnabled = !PreviewGlobalOff };
        _allClients =
        [
            new() { Id = 1, ClientGuid = "a1", MachineName = "LAB-PC-01", LastKnownIp = "192.168.1.11", IsOnline = true,  IsEnabled = true,  LastSeenAt = now, RoomId = 1 },
            new() { Id = 2, ClientGuid = "b2", MachineName = "LAB-PC-02", LastKnownIp = "192.168.1.12", IsOnline = true,  IsEnabled = false, LastSeenAt = now, RoomId = 1 },
            new() { Id = 3, ClientGuid = "c3", MachineName = "LAB-PC-03", LastKnownIp = "100.64.0.10",   IsOnline = true,  IsEnabled = true,  UsingFallback = true, LastSeenAt = now, RoomId = 2 },
            new() { Id = 4, ClientGuid = "d4", MachineName = "LAB-PC-04", LastKnownIp = "192.168.1.14", IsOnline = false, IsEnabled = true,  LastSeenAt = now.AddHours(-3), RoomId = 2 },
            new() { Id = 5, ClientGuid = "e5", MachineName = "LAB-PC-05", LastKnownIp = null,           IsOnline = false, IsEnabled = false, LastSeenAt = now.AddDays(-2), RoomId = null },
        ];

        // ตัวเลือกห้อง (WP3) - เติมข้อมูลปลอมด้วย ไม่งั้น RoomFilterCombo จะโล่งเปล่าตอนตรวจงาน UI
        _allRooms =
        [
            new() { Id = 1, Name = "ห้อง 1", ClientCount = 2 },
            new() { Id = 2, Name = "ห้อง 2", ClientCount = 2 },
        ];

        // UI-5 (2026-11-04, --liveview-sample): ห้อง dev ไม่มี VNC จริง ต้องมีเครื่องสมมติมากพอ (~24
        // เครื่อง) ให้เห็นผังที่นั่ง/ตัวกรอง/ป้ายครบทุกสถานะในภาพเดียว - แทนที่ _allClients/_allRooms ชุด
        // เล็ก 5 เครื่องด้านบนทั้งหมด (opt-in เพื่อให้ยังทดสอบ empty state 5 เครื่องเดิมของ Clients ได้
        // ถ้าไม่ใส่ธงนี้) ดู SeedLiveViewPreviewClients สำหรับการกระจายสถานะ
        if (PreviewLiveView)
        {
            (_allClients, _allRooms, var raiseHandSample, var examRoomIds, var eventSample) = SeedLiveViewPreviewClients(now);
            _raiseHandQueue = raiseHandSample;
            _liveViewExamClientGuids = _allClients.Where(c => c.RoomId is { } rid && examRoomIds.Contains(rid)).Select(c => c.ClientGuid).ToHashSet();
            foreach (var (machineName, at) in eventSample)
            {
                _liveViewRecentEventAt[machineName] = at;
            }
        }

        RefreshGlobalStateUi();
        ApplyClientsFilter();

        // แท็บอื่นตั้งใจปล่อยว่าง เพื่อให้เห็น empty state ของจริงตอนไล่ตรวจ
        RulesEmptyText.Visibility = Visibility.Visible;
        LogsEmptyText.Visibility = Visibility.Visible;
        AuditLogEmptyText.Visibility = Visibility.Visible;
        if (PreviewLogsSample)
        {
            _allLogs =
            [
                new() { Id = 1, MachineName = "LAB-PC-07", ProcessPath = @"C:\Users\student\Downloads\BlueStacksInstaller.exe", DetectedPublisher = "BlueStack Systems, Inc.", WasSignedMatch = true, MatchedRuleName = "Emulator", ActionTaken = "ปิดโปรแกรม", Timestamp = now.AddMinutes(-3) },
                new() { Id = 2, MachineName = "LAB-PC-12", ProcessPath = @"C:\Games\Roblox\RobloxPlayerBeta.exe", DetectedPublisher = "Roblox Corporation", WasSignedMatch = true, MatchedRuleName = "เกม", ActionTaken = "ปิดโปรแกรม", Timestamp = now.AddMinutes(-18) },
                new() { Id = 3, MachineName = "LAB-PC-03", ProcessPath = @"D:\portable\game.exe", DetectedPublisher = null, WasSignedMatch = false, MatchedRuleName = "บล็อกตามแฮช", ActionTaken = "ปิดโปรแกรม", Timestamp = now.AddHours(-2) },
            ];
            ApplyLogsFilter();
            AuditLogGrid.ItemsSource = new List<ActivityLogEntryDto>
            {
                new() { Id = 1, Timestamp = now.AddMinutes(-5), Category = "AdminAction", Severity = "Info", EventType = "RuleCreated", Description = "สร้างกฎโปรแกรม 'Emulator' (publisher: BlueStack Systems, Inc.) และเปิดใช้งานกับทุกเครื่องในแล็บ", ActorUsername = "admin", TargetMachineName = null },
                new() { Id = 2, Timestamp = now.AddMinutes(-40), Category = "AgentConnectivity", Severity = "Warning", EventType = "AgentOffline", Description = "เครื่องหลุดการเชื่อมต่อเกิน 60 วินาที", TargetMachineName = "LAB-PC-04" },
                new() { Id = 3, Timestamp = now.AddHours(-3), Category = "SystemEvent", Severity = "Error", EventType = "BackupFailed", Description = "สำรองข้อมูลไม่สำเร็จ: ปลายทางเต็ม" },
            };
            AuditLogEmptyText.Visibility = Visibility.Collapsed;
        }

        // WP4-2 (2026-11-01): --raisehand-sample ใส่คิวตัวอย่าง 3 แถวตรงกับ renderVals ของ
        // docs/wireframes/tc-raisehand.dc.html (COM-26/โปรแกรมค้าง/2 นาที ฯลฯ) ผูกกับเครื่อง LAB-PC-01..03
        // ที่มีอยู่แล้วด้านบน เพื่อให้เห็นแถวไฮไลต์สีส้มใน ClientsGrid พร้อมกันในภาพเดียว - ข้ามถ้า
        // --liveview-sample ใส่คิวของตัวเองไปแล้ว (กันเขียนทับกัน)
        if (PreviewRaiseHand && !PreviewLiveView)
        {
            _raiseHandQueue =
            [
                new() { Id = 1, ClientGuid = "a1", MachineName = "LAB-PC-01", StudentName = "สมชาย ใจดี", Reason = "โปรแกรมค้าง", RaisedAt = now.AddMinutes(-2), QueuePosition = 1 },
                new() { Id = 2, ClientGuid = "b2", MachineName = "LAB-PC-02", StudentName = null, Reason = "ทำไม่เป็น", Note = "ไม่รู้จะกดตรงไหนต่อ", RaisedAt = now.AddMinutes(-1), QueuePosition = 2 },
                new() { Id = 3, ClientGuid = "c3", MachineName = "LAB-PC-03", StudentName = "มานี มีนา", Reason = "เว็บเข้าไม่ได้", RaisedAt = now.AddSeconds(-10), QueuePosition = 3 },
            ];
            ApplyClientsFilter(); // rebind ClientsGrid ใหม่ให้ HasRaisedHand ที่เพิ่งเติมมีผล (ดู ApplyClientsFilter)
        }
        else if (PreviewLiveView)
        {
            ApplyClientsFilter(); // เช่นกัน - ให้ HasRaisedHand ของชุดข้อมูล Live View มีผลกับ ClientsGrid ด้วย
        }
        ApplyRaiseHandQueueUi();

        if (PreviewLiveView)
        {
            if (!string.IsNullOrEmpty(PreviewLiveViewFilter))
            {
                switch (PreviewLiveViewFilter.ToLowerInvariant())
                {
                    case "hand": LiveViewFilterHandButton.IsChecked = true; _liveViewFilterHand = true; break;
                    case "online": LiveViewFilterOnlineButton.IsChecked = true; _liveViewFilterOnline = true; break;
                    case "event": LiveViewFilterEventButton.IsChecked = true; _liveViewFilterEvent = true; break;
                }
            }

            if (PreviewLiveViewSize is { } size)
            {
                LiveViewSizeSlider.Value = size;
            }

            MainTabControl.SelectedItem = LiveViewTabItem;

            SyncLiveViewGrid();

            // --liveview-hover/--liveview-select จำลองผลเมาส์ hover/Ctrl+คลิกตรงๆ เพราะ --shot ไม่ได้
            // ขับเมาส์จริง (ดู PreviewLiveViewHover/PreviewLiveViewSelect)
            var orderedCells = ComputeLiveViewTargets()
                .Select(c => _liveViewCells.TryGetValue(c.ClientGuid, out var cell) ? cell : null)
                .Where(cell => cell is not null)
                .Cast<LiveViewCell>()
                .ToList();

            // เลือก cell "ออนไลน์" ตัวแรกมาบังคับ hover (hover panel ซ่อนเองถ้าออฟไลน์ - ดู CreateLiveViewCell) ไม่งั้นภาพที่ได้จะไม่ตรงพฤติกรรมจริง
            if (PreviewLiveViewHover && orderedCells.FirstOrDefault(c => c.Client.IsOnline) is { } hoverCell)
            {
                hoverCell.HoverPanel.Visibility = Visibility.Visible;
            }

            if (PreviewLiveViewSelect)
            {
                foreach (var cell in orderedCells.Take(2))
                {
                    _liveViewSelectedGuids.Add(cell.Client.ClientGuid);
                    cell.SelectionOverlay.Visibility = Visibility.Visible;
                }
                UpdateLiveViewBulkActionsButton();
            }
        }

        // WP4b (2026-10-30): --users-sample ใส่แถวตัวอย่างแทน empty state (ดู PreviewUsers) - ผสม
        // built-in/Admin/Teacher ให้เห็นทุกปุ่มที่ disable ตามเงื่อนไข (DELETE/เปลี่ยน Role ของ built-in)
        if (PreviewUsers)
        {
            UsersGrid.ItemsSource = new List<UserDto>
            {
                new() { Id = 1, Username = "Administrator", DisplayName = "Administrator", IsBuiltIn = true, Role = "Admin", CreatedAt = now.AddYears(-1) },
                new() { Id = 2, Username = "teacher01", DisplayName = "ครูสมชาย", Role = "Teacher", CreatedAt = now.AddMonths(-2), LastLoginAt = now.AddHours(-1) },
                new() { Id = 3, Username = "admin02", DisplayName = "ผู้ดูแลคนที่สอง", Role = "Admin", HasDefaultPassword = true, CreatedAt = now.AddDays(-5) },
            };
            UsersEmptyText.Visibility = Visibility.Collapsed;
        }
        else
        {
            UsersEmptyText.Visibility = Visibility.Visible;
        }

        // เลือกแถวแรกเฉพาะเมื่อสั่ง (--select) - ต้องถ่ายได้ทั้งสองแบบเพื่อเทียบว่าตารางขยับไหม
        // ตอนแถบ "ที่เลือก" โผล่ขึ้นมา
        if (PreviewSelectFirst && ClientsGrid.Items.Count > 0)
        {
            ClientsGrid.SelectedIndex = 0;
        }

        for (var i = 0; i < PreviewSelectCount && i < ClientsGrid.Items.Count; i++)
        {
            ClientsGrid.SelectedItems.Add(ClientsGrid.Items[i]);
        }

        if (!string.IsNullOrEmpty(PreviewTab))
        {
            var matchedOuterTab = false;
            foreach (TabItem item in MainTabControl.Items)
            {
                if (string.Equals(item.Header as string, PreviewTab, StringComparison.OrdinalIgnoreCase))
                {
                    MainTabControl.SelectedItem = item;
                    matchedOuterTab = true;
                    break;
                }
            }

            // WP2-1 (2026-10-31): Website Control มีแท็บย่อยซ้อนอยู่อีกชั้น (ดู WebsiteControlPage.xaml) -
            // ถ้าหาไม่เจอในแท็บหลัก ลองหาในแท็บย่อยของ Website Control แทน ให้ --tab=ป้องกันการเลี่ยง
            // จับภาพแท็บย่อยนั้นได้ตรงๆ โดยไม่ต้องเพิ่ม CLI flag ใหม่
            if (!matchedOuterTab && WebsiteControlPage.TrySelectTab(PreviewTab))
            {
                MainTabControl.SelectedItem = WebsiteControlTabItem;
            }
        }

        if (PreviewFullscreen)
        {
            _liveViewFullscreenClientGuid = _allClients[0].ClientGuid;
            FullscreenStatusText.Text = string.Empty;
            SetToggleTargetInputButtonVisual(blocked: false);
            SetFullscreenControl(false);
            EnterFullscreenChrome(_allClients[0]);
#if DEBUG
            FullscreenImage.Source = CreateLiveViewPreviewBitmap(_allClients[0].MachineName);
#endif
            LiveViewFullscreenOverlay.Visibility = Visibility.Visible;
        }

        if (PreviewInspectorCollapsed)
        {
            SetInspectorCollapsed(true);
        }

        // orchestrator review 2026-11-04 - ดู PreviewSubView
        if (string.Equals(PreviewSubView, "client-settings", StringComparison.OrdinalIgnoreCase)
            && _allClients.Count > 0)
        {
            OpenClientSettingsInSidePanel(_allClients[0]);
        }

        // UI-11: ภาพตรวจ dialog/แผงที่ย้าย
        if (_allClients.Count > 0)
        {
            switch (PreviewSubView?.ToLowerInvariant())
            {
                case "processes": OpenRunningProcessesDialog(_allClients[0]); break;
                case "pending": OpenPendingCommandsDialog(_allClients[0]); break;
                case "overrides": OpenRuleOverridesDialog(_allClients[0]); break;
                case "actions": OpenActionPanelInSidePanel(_allClients[0]); break;
            }
        }

        // orchestrator review 2026-11-04 - ดู PreviewDialog (Push ไม่ await เพราะแค่ต้องการให้ dialog
        // ลอยอยู่ตอนถ่ายภาพ ไม่ต้องรอปิด)
        if (string.Equals(PreviewDialog, "broadcast", StringComparison.OrdinalIgnoreCase)
            && Window.GetWindow(this) is MainWindow previewMainWindow)
        {
            previewMainWindow.DialogHost.Push(new BroadcastMessageWindow(0), _ => { });
        }

        if (PreviewSidebarExpanded)
        {
            SetSidebarCollapsed(false, persist: false);
        }

        if (PreviewSidebarCollapsed)
        {
            SetSidebarCollapsed(true, persist: false);
        }

        if (PreviewAnnouncements)
        {
            ReportServerUnreachable("ไม่สามารถเชื่อมต่อ 192.0.2.1:8787 (ข้อมูลปลอม)");
            OnHubConnectionStateChanged(false);
        }

        if (PreviewToasts)
        {
            ToastService.Success("ส่งคำสั่ง \"ล็อกหน้าจอ\" ไป 5 เครื่อง", "ดูผล", () => { });
            ToastService.Info("คืนค่าที่บันทึกไว้แล้ว");
            ToastService.Error("ลบกฎไม่สำเร็จ - Server ตอบกลับ 500");
        }

        StatusText.Text = "โหมดตรวจ UI (ข้อมูลปลอม)";
    }

    /// <summary>
    /// UI-5 (2026-11-04, --liveview-sample): สร้างเครื่องสมมติ 24 เครื่อง 2 ห้อง ผสมสถานะให้ครบตามที่
    /// orchestrator ขอ (ออนไลน์/ออฟไลน์/ยกมือ/โหมดสอบ/มีเหตุการณ์) เพื่อตรวจ layout/ตัวกรอง/ป้าย/การเลือก/
    /// ปรับขนาดในภาพเดียว โดยไม่ต้องมี VNC server จริง (ดู CreateLiveViewPreviewBitmap/AddCellToGrid)
    ///
    /// ห้อง 1 (16 เครื่อง, ผังที่นั่ง 4x4): กำลังมีโหมดสอบทำงานอยู่ - ห้อง 2 (8 เครื่อง, 2x4): ไม่มี
    /// เพื่อให้สลับ RoomCombo แล้วเห็น badge "สอบ" หายไป/โผล่มาจริง
    /// </summary>
    private static (List<ClientMachineDto> Clients, List<RoomDto> Rooms, List<RaiseHandQueueEntryDto> RaiseHand,
        HashSet<int> ExamRoomIds, List<(string MachineName, DateTime At)> Events) SeedLiveViewPreviewClients(DateTime now)
    {
        var clients = new List<ClientMachineDto>();
        var id = 1;

        void AddRoom(int roomId, int rows, int cols, int offlineCount, string namePrefix, string[] studentNames)
        {
            var seat = 0;
            for (var r = 1; r <= rows; r++)
            {
                for (var c = 1; c <= cols; c++)
                {
                    seat++;
                    var guid = $"liveview-{roomId}-{seat}";
                    var isOnline = seat > offlineCount; // เครื่องแรกๆ ของห้อง = ออฟไลน์ ให้เห็นผสมกันทั้งผัง ไม่กระจุกท้ายแถว
                    var studentName = isOnline && seat - offlineCount <= studentNames.Length
                        ? studentNames[seat - offlineCount - 1]
                        : null;

                    clients.Add(new ClientMachineDto
                    {
                        Id = id++,
                        ClientGuid = guid,
                        MachineName = $"{namePrefix}-{seat:D2}",
                        LastKnownIp = isOnline ? $"192.168.{roomId}.{10 + seat}" : null,
                        IsOnline = isOnline,
                        IsEnabled = true,
                        LastSeenAt = isOnline ? now : now.AddHours(-2),
                        RoomId = roomId,
                        SeatRow = r,
                        SeatCol = c,
                        CurrentStudentId = studentName is null ? null : seat,
                        CurrentStudentName = studentName,
                        CurrentStudentCode = studentName is null ? null : $"S{seat:D3}"
                    });
                }
            }
        }

        AddRoom(1, 4, 4, offlineCount: 3, "LAB-PC",
            ["สมชาย ใจดี", "มานี มีนา", "วิชัย แสนดี", "สุดา ใจงาม", "ประเสริฐ มั่งมี", "กนกวรรณ สุขใจ"]);
        AddRoom(2, 2, 4, offlineCount: 2, "LAB2-PC",
            ["อนันต์ ชัยชนะ", "พิมพ์ชนก แก้วตา"]);

        var rooms = new List<RoomDto>
        {
            new() { Id = 1, Name = "ห้องคอม 1", ClientCount = clients.Count(c => c.RoomId == 1) },
            new() { Id = 2, Name = "ห้องคอม 2", ClientCount = clients.Count(c => c.RoomId == 2) }
        };

        // ยกมือ 3 เครื่อง (2 ห้อง 1, 1 ห้อง 2) - ต้องตรงกับ ClientGuid จริงใน clients ข้างบน
        var raiseHand = new List<RaiseHandQueueEntryDto>
        {
            new() { Id = 1, ClientGuid = "liveview-1-5", MachineName = "LAB-PC-05", StudentName = "สมชาย ใจดี", Reason = "โปรแกรมค้าง", RaisedAt = now.AddMinutes(-2), QueuePosition = 1 },
            new() { Id = 2, ClientGuid = "liveview-1-9", MachineName = "LAB-PC-09", StudentName = null, Reason = "ทำไม่เป็น", RaisedAt = now.AddMinutes(-1), QueuePosition = 2 },
            new() { Id = 3, ClientGuid = "liveview-2-3", MachineName = "LAB2-PC-03", StudentName = "อนันต์ ชัยชนะ", Reason = "เว็บเข้าไม่ได้", RaisedAt = now.AddSeconds(-20), QueuePosition = 3 }
        };

        var examRoomIds = new HashSet<int> { 1 };

        // มีเหตุการณ์ 4 เครื่อง (ภายใน 5 นาทีที่แล้ว) - ต้องเป็น online เพราะออฟไลน์ไม่มีทางส่ง log ได้
        var events = new List<(string MachineName, DateTime At)>
        {
            ("LAB-PC-06", now.AddMinutes(-1)),
            ("LAB-PC-10", now.AddSeconds(-30)),
            ("LAB-PC-14", now.AddMinutes(-3)),
            ("LAB2-PC-05", now.AddMinutes(-2))
        };

        return (clients, rooms, raiseHand, examRoomIds, events);
    }
#endif

    // ==================== Sidebar / ธีม (2026-09-09) ====================

    /// <summary>
    /// ปุ่มสองตัวนี้อยู่ใน ControlTemplate ของ MainTabControl จึง **ไม่มี field ที่ x:Name สร้างให้**
    /// (element ใน template อยู่คนละ namescope กับหน้าต่าง) ต้องดึงออกมาเองด้วย Template.FindName
    /// หลัง template ถูก apply แล้วเท่านั้น - ทำใน Loaded ซึ่งการันตีว่าเลยจุดนั้นไปแล้ว
    ///
    /// ที่ต้องถือ reference ไว้เพราะต้องตั้ง "สถานะเริ่มต้น" ของทั้งสองปุ่มให้ตรงกับค่าที่จำไว้ตอน
    /// เปิดหน้าต่าง (ไอคอนลูกศรชี้ถูกด้าน / ไอคอนพระอาทิตย์-พระจันทร์ตรงกับธีมปัจจุบัน) - ถ้าอัพเดต
    /// จาก sender ใน Click อย่างเดียวจะถูกก็ต่อเมื่อผู้ใช้กดแล้วเท่านั้น
    /// </summary>
    private Button? _sidebarCollapseButton;
    private Button? _themeToggleButton;

    private void ApplySidebarAndThemeState()
    {
        _sidebarCollapseButton = MainTabControl.Template.FindName("SidebarCollapseButton", MainTabControl) as Button;
        _themeToggleButton = MainTabControl.Template.FindName("ThemeToggleButton", MainTabControl) as Button;

        SetSidebarCollapsed(SettingsService.Current.Ui.SidebarCollapsed, persist: false);
        UpdateThemeToggleButton();

        // ธีมเปลี่ยนได้จากทางอื่นด้วย (ผู้ใช้สลับธีมของ Windows ทั้งเครื่องขณะที่ตั้งไว้เป็น "ตามระบบ")
        // ไม่ใช่แค่จากปุ่มนี้ จึงต้องฟัง event แทนที่จะอัพเดตเฉพาะตอนกดปุ่ม
        ThemeService.ThemeChanged += UpdateThemeToggleButton;
        // UI-2 (2026-11-03): เดิมปลด subscribe ที่ Window.Closed ของตัวเอง - ย้ายไปปลดใน ShutdownAsync()
        // แทน (ไม่มี Closed event แล้วตอนเป็น UserControl)
    }

    private void SetSidebarCollapsed(bool collapsed, bool persist)
    {
        // ตั้งที่ TabControl ตัวเดียว - Nav.IsCollapsed ประกาศเป็น Inherits จึงไหลลงไปถึงแถวเมนูทุกแถว
        // หัวข้อกลุ่ม ปุ่มท้าย sidebar และ trigger ที่ย่อความกว้างของ sidebar เองพร้อมกันทั้งหมด
        Nav.SetIsCollapsed(MainTabControl, collapsed);
        // M0-3: sidebar หดไม่มีหัวกลุ่มให้กดกาง -> แสดงทุกหน้า · ขยายกลับแล้วพับตามที่จำไว้
        ApplyNavMenu();

        if (_sidebarCollapseButton is not null)
        {
            Nav.SetIcon(_sidebarCollapseButton, collapsed ? "chevron-right" : "chevron-left");
            _sidebarCollapseButton.Content = collapsed ? string.Empty : "ย่อเมนู";
            _sidebarCollapseButton.ToolTip = collapsed ? "ขยายเมนู" : "ย่อเมนู";
        }

        if (!persist)
        {
            return;
        }

        var settings = SettingsService.Current;
        settings.Ui.SidebarCollapsed = collapsed;
        var (success, error) = SettingsService.Save(settings);
        if (!success)
        {
            // จำไม่ได้ก็ไม่เป็นไร sidebar ในรอบนี้ย่อ/ขยายไปแล้วตามที่กด
            ConsoleDiagnostics.WriteLine($"DashboardWindow: จำสถานะ sidebar ไม่สำเร็จ ({error})");
        }
    }

    private void UpdateThemeToggleButton()
    {
        if (_themeToggleButton is null)
        {
            return;
        }

        // ไอคอนบอก "สิ่งที่จะได้ถ้ากด" ไม่ใช่ "สถานะตอนนี้" - ตอนอยู่ธีมสว่างจึงเป็นพระจันทร์ (กดแล้วมืด)
        var dark = ThemeService.IsDarkActive;
        Nav.SetIcon(_themeToggleButton, dark ? "sun" : "moon");
        _themeToggleButton.Content = dark ? "ธีมสว่าง" : "ธีมมืด";
    }

    private void SidebarCollapseButton_Click(object sender, RoutedEventArgs e) =>
        SetSidebarCollapsed(!Nav.GetIsCollapsed(MainTabControl), persist: true);

    // M0-3: ApplyRolePermissions (ซ่อนแท็บ "ผู้ใช้" ของ Teacher) ถูกแทนที่ด้วยเมนูจากโมดูล+บทบาททั้งหมด -
    // ดู DashboardWindow.NavMenu.cs · TabItem ที่ Visibility=Collapsed ซ่อนทั้งแถวเมนูและเนื้อหาพร้อมกัน
    // (Nav.cs อธิบายว่า TabItem เป็น ItemContainer ของแถว sidebar ไปด้วย)

    private void ThemeToggleButton_Click(object sender, RoutedEventArgs e) => ThemeService.Toggle();

    public DashboardWindow(ApiClient apiClient)
    {
        InitializeComponent();

        // P2-C3: Live View เต็มจอไม่แสดง toast - ผูกกับ overlay โดยตรงจะได้ไม่ต้องไล่ใส่ทุกจุดที่เปิด/ปิดเต็มจอ
        LiveViewFullscreenOverlay.IsVisibleChanged += (_, e) => ToastService.Suppressed = (bool)e.NewValue;
        _apiClient = apiClient;

        // แถบหัวแสดงประกาศของทั้งระบบจากศูนย์กลางตัวเดียว (WP6) - ใครรู้ว่าเกิด/หายก็ Set/Clear ที่นี่
        HeaderBar.Center = _announcements;

        // หน้าที่เคยเป็นหน้าต่างลอย (WP6) ถูกสร้างโดย XAML ข้างบน จึงต้องส่ง ApiClient ให้ทีหลัง
        ProgramReviewPage.Initialize(_apiClient);
        WebsiteControlPage.Initialize(_apiClient);
        SettingsPage.Initialize(_apiClient);
        ModulesPage.Initialize(_apiClient);
        ModulesPage.ModulesChanged += OnModulesChanged;
        // P1-C: หน้าแจก/เก็บไฟล์ - ถาม Server เอง (งานเก็บอยู่ที่ Server) ใช้รายการเครื่อง/การเลือกจากแท็บ Clients
        FilesPage.Initialize(_apiClient, _labHubClient, () => _allClients,
            () => ClientsGrid.SelectedItems.Cast<ClientMachineDto>().ToList());

        // M1-4: หน้าสอบ (คุมสอบ/ชุดสอบ/คลังโจทย์/ผลสอบ) ถาม Server เอง · คุมสอบอัปเดตสดจาก LabHub
        ExamProctorPage.Initialize(_apiClient, _labHubClient, () => _allClients);
        ExamSetsPage.Initialize(_apiClient, () => _allClients);
        ExamBankPage.Initialize(_apiClient);
        ExamGradePage.Initialize(_apiClient);
        ExamSetsPage.RoundCreated += async id =>
        {
            MainTabControl.SelectedItem = ProctorTabItem;
            await ExamProctorPage.ShowRoundAsync(id);
        };

        // UI-4 (2026-11-04): หน้าแรก - ปุ่มลัด 3 ปุ่มใช้ dialog เดิมจาก UI-3b ตรงๆ (เรียก handler เดิม
        // ของแถบคำสั่ง Clients ซ้ำ ไม่มี logic ใหม่ - BroadcastMessageButton_Click/OpenExamModeButton_Click
        // อ่าน ClientsGrid.SelectedItems เอง ถ้าไม่มีเครื่องถูกเลือกไว้ก็ fallback เป็น "ทั้งห้อง" อยู่แล้ว
        // ตรงกับความหมายของปุ่มลัดบนหน้านี้พอดี)
        HomePage.Initialize(_apiClient);
        HomePage.LockAllRequested += async () => await LockAllAsync();
        HomePage.UnlockAllRequested += async () => await UnlockAllAsync();
        HomePage.SendMessageRequested += () => BroadcastMessageButton_Click(this, new RoutedEventArgs());
        HomePage.ExamModeRequested += () => MainTabControl.SelectedItem = ProctorTabItem;
        HomePage.ViewRaiseHandQueueRequested += () => MainTabControl.SelectedItem = RaiseHandTabItem;

        // Esc ปิดแผงข้อมูลเครื่อง - ฟังแบบ handledEventsToo เพราะ DataGrid ที่ถือ focus อยู่อาจ mark
        // Esc ว่าจัดการแล้ว (ดู Window_KeyDown สำหรับกรณีที่ตั้งใจไม่แย่ง)
        AddHandler(KeyDownEvent, new KeyEventHandler(Window_KeyDown), handledEventsToo: true);

        // สลับเวลาไทย/UTC ในหน้าตั้งค่า -> ตารางที่เปิดอยู่ต้องเปลี่ยนทันที ไม่ใช่รอรอบ refresh
        TimeDisplay.ModeChanged += OnTimeDisplayModeChanged;

        // UI-13: แถบสถานะล่างโชว์แค่ปลายทางที่ต่ออยู่ (ไม่ซ้ำคำว่า "Server:" - ไอคอน wifi บอกความหมายอยู่แล้ว)
        ServerLabel.Text = _apiClient.BaseUrl ?? "-";
        // WP4b (2026-10-30): แถบล่างโชว์ชื่อที่แสดงแทน username ตามที่ roadmap ระบุ (ApiClient.DisplayName
        // fallback เป็น Username เองถ้า login response ไม่มีชื่อที่แสดง - ดู ApiClient.LoginAsync) ค่า "-"
        // เป็น placeholder เดิมของ FooterUserText.Text = _apiClient.Username ?? "-" (ตอนยังไม่ login เช่น
        // โหมดตรวจ UI ที่ไม่ผ่าน LoginAsync เลย DisplayName จึงยังเป็นค่าว่างเปล่าตาม default ของ ApiClient)
        // UI-13: ชื่อผู้ใช้ย้ายจากแถบล่างไป footer ของ sidebar (Nav.UserName - ส่งเข้า template)
        Nav.SetUserName(MainTabControl, string.IsNullOrEmpty(_apiClient.DisplayName) ? "-" : _apiClient.DisplayName);
        // M0-3: เมนูสร้างจากโมดูล + บทบาท (ซ่อนหน้าที่ไม่มีสิทธิ์ทันทีจากบทบาท · โมดูลที่เปิดมาจาก Server ตอน Loaded)
        InitNavMenu();
        Loaded += async (_, _) =>
        {
            ApplySidebarAndThemeState();

            // UI-3c (2026-11-03): subscribe ครั้งเดียวตอน Loaded (ตอนนี้ visual tree พาดผ่าน MainWindow
            // แล้วแน่นอน - ตอน constructor ยังไม่ได้ฝังเข้า DashboardHost) - ปลด subscribe คู่กันใน
            // ShutdownAsync (ดู comment ที่นั่น) เพราะ MainWindow.SidePanel อายุยืนกว่า instance นี้
            if (Window.GetWindow(this) is MainWindow mw)
            {
                mw.SidePanel.Closed += OnSidePanelClosed;

                // UI-5 (2026-11-04): "หยุดดึงภาพทั้งหมดเมื่อออกจากแท็บหรือ minimize" - ออกจากแท็บคุมไว้
                // แล้วที่ MainTabControl_SelectionChanged ส่วน minimize ต้องดักที่ระดับ host window
                // (DashboardWindow เป็น UserControl เอง ไม่มี WindowState ของตัวเอง) เก็บ reference ไว้
                // ปลด subscribe คู่กันใน ShutdownAsync
                _hostWindow = mw;
                mw.StateChanged += OnHostWindowStateChanged;
            }
#if DEBUG
            if (PreviewMode)
            {
                SeedPreviewData();
                return;
            }
#endif
            // M0-3: ถามโมดูลที่เปิด + กลุ่มเมนูที่พับไว้ของบัญชีนี้ก่อนโหลดข้อมูลหน้าต่างๆ
            await LoadNavStateAsync();
            await LoadAllDataAsync();
#if DEBUG
            // โหมดตรวจ UI แบบ --live= (ล็อกอินจริง): ตั้ง sidebar ตาม --sidebar-expanded/--sidebar-collapsed
            if (PreviewSidebarExpanded)
            {
                SetSidebarCollapsed(false, persist: false);
            }
            else if (PreviewSidebarCollapsed)
            {
                SetSidebarCollapsed(true, persist: false);
            }

            // เลือกหน้าตาม --tab= หลังข้อมูลจริงโหลดแล้ว
            if (!string.IsNullOrEmpty(PreviewTab))
            {
                foreach (TabItem item in MainTabControl.Items)
                {
                    if (string.Equals(item.Header as string, PreviewTab, StringComparison.OrdinalIgnoreCase)
                        && item.Visibility == Visibility.Visible)
                    {
                        MainTabControl.SelectedItem = item;
                        break;
                    }
                }
            }

            // P1-C: โหมด --live= เลือกแถว/หุบแผงตามธง --select / --select-count=N / --inspector-collapsed (ตรวจแผงขวากับข้อมูลจริง)
            if (ReferenceEquals(MainTabControl.SelectedItem, ClientsTabItem))
            {
                var selectN = PreviewSelectFirst ? 1 : PreviewSelectCount;
                for (var i = 0; i < selectN && i < ClientsGrid.Items.Count; i++)
                {
                    ClientsGrid.SelectedItems.Add(ClientsGrid.Items[i]);
                }

                if (PreviewInspectorCollapsed && selectN > 0)
                {
                    SetInspectorCollapsed(true);
                }
            }
#endif
        };

        _liveViewPool = new VncSessionPool(_apiClient, _labHubClient);

        // auto refresh ทุกกี่วิตาม Settings (ค่า default เดิมคือ 10 วิ) จะได้ไม่ต้องกด REFRESH เอง -
        // หยุดเองตอนปิดหน้าต่างกันเรียก LoadAllDataAsync ทับ ApiClient ที่ปิดไปแล้ว
        _autoRefreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(SettingsService.Current.Connection.DashboardPollIntervalSeconds)
        };
        _autoRefreshTimer.Tick += async (_, _) =>
        {
            await LoadAllDataAsync();

            // AUDIT LOG ไม่รวมอยู่ใน LoadAllDataAsync (volume สูง โหลดเฉพาะตอนแท็บ active เท่านั้น) -
            // รีเฟรชหน้าปัจจุบันเพิ่มเฉพาะตอนแท็บย่อย Audit เปิดอยู่จริง (WP3-5: Audit ย้ายจาก TabItem
            // แยกมาเป็นแท็บย่อยใน LogsTabItem - ดู SetLogsSubTab/_auditSubTabSelected)
            if (ReferenceEquals(MainTabControl.SelectedItem, LogsTabItem) && _auditSubTabSelected)
            {
                await LoadActivityLogPageAsync();
            }

            // ประวัติการใช้เครื่อง (WP3-5) - ไม่รวมอยู่ใน LoadAllDataAsync ด้วยเหตุผลเดียวกัน โหลดเฉพาะ
            // ตอนแท็บนี้ active เท่านั้น
            if (ReferenceEquals(MainTabControl.SelectedItem, AttendanceTabItem))
            {
                await LoadAttendanceAsync();
            }
        };
        _autoRefreshTimer.Start();

        // debounce ตอนพิมพ์ filter client GUID ของ Audit Log - กันยิง request ทุกตัวอักษรที่พิมพ์
        _auditLogFilterDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _auditLogFilterDebounceTimer.Tick += async (_, _) =>
        {
            _auditLogFilterDebounceTimer.Stop();
            _auditLogPage = 1;
            await LoadActivityLogPageAsync();
        };

        // debounce ช่องค้นหา Attendance (WP3-5) - เหตุผลเดียวกับ Audit Log ข้างบน
        _attendanceFilterDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _attendanceFilterDebounceTimer.Tick += async (_, _) =>
        {
            _attendanceFilterDebounceTimer.Stop();
            await LoadAttendanceAsync();
        };

        // อัพเดต interval แบบ live ทันทีที่บันทึก Settings ใหม่ - ไม่ต้อง restart Console (ดู SettingsWindow)
        SettingsService.Changed += OnSettingsChanged;

        // SignalR เป็นชั้นเสริมคู่ขนานกับ DispatcherTimer ข้างบน (ไม่แทนที่) - ทำให้ตารางเครื่องอัปเดต
        // ไวขึ้นโดยไม่ต้องรอรอบ poll ถ้า SignalR หลุด/ต่อไม่ได้ ตาราง ยังอัปเดตปกติผ่าน auto refresh เดิม
        _labHubClient.ClientStatusChanged += OnClientStatusChangedFromHub;
        _labHubClient.ConnectionStateChanged += OnHubConnectionStateChanged;
        _labHubClient.RaiseHandQueueChanged += OnRaiseHandQueueChangedFromHub;
        _ = _labHubClient.StartAsync(_apiClient.BaseUrl!, CancellationToken.None);

        // Step 4h: กัน Alt+F4 (หรือทางอื่นที่ทำให้ Window พยายามปิด เช่นปุ่ม X บน title bar) ปิด Console
        // ทั้งที่ครูกำลังคุมเครื่อง target อยู่เต็มจอ - **ตั้งใจไม่ใช้วิธี "ดัก PreviewKeyDown แล้ว
        // e.Handled=true" เพื่อกัน Alt+F4 โดยตรง** เพราะ verify แล้วจาก 2 แหล่งอิสระ (WPF community
        // discussion) ว่าวิธีนั้น "fragile/incomplete" - Alt+F4 ถูก Windows แปลงเป็น WM_SYSCOMMAND
        // (SC_CLOSE) ที่อาจไปถึง window โดยไม่ผ่าน routed keyboard event pipeline ปกติเสมอไป วิธีที่
        // เชื่อถือได้จริงตามคำแนะนำที่ verify มาคือดักที่ Window.Closing (ครอบคลุมทุกทางที่ทำให้ Window
        // ปิดพร้อมกันหมด ไม่ใช่แค่ Alt+F4) แล้ว cancel ถ้ายังอยู่ใน fullscreen input capture
        // UI-2 (2026-11-03): ย้ายออกจาก Window.Closing/Closed ของตัวเอง (ตอนนี้เป็น UserControl ไม่มี
        // event พวกนี้แล้ว) เป็น method สาธารณะ 2 ตัวที่ MainWindow (host window ตัวเดียวตลอด process)
        // เรียกเองตอนที่เหมาะสม - ดู CanCloseHost()/ShutdownAsync() ด้านล่าง
    }

    /// <summary>
    /// UI-2 (2026-11-03): แทนที่ `Closing += ...` เดิม - MainWindow.xaml.cs เรียกจาก Window.Closing ของ
    /// ตัวเองเฉพาะตอน Dashboard view กำลังแสดงอยู่จริง (ไม่เรียกตอนยังอยู่หน้าล็อกอิน) คืน false แปลว่า
    /// ห้ามปิด (ครอบคลุม Alt+F4/ปุ่ม X เหมือน Window.Closing เดิมทุกประการ เพราะ host เดียวกันรับ
    /// WM_SYSCOMMAND เดิมอยู่แล้ว)
    /// </summary>
    public bool CanCloseHost()
    {
        if (_liveViewFullscreenClientGuid is not null)
        {
            ToastService.Info("กด \"กลับไปจอรวม\" ก่อนปิดโปรแกรม (กำลังควบคุมเครื่อง target แบบเต็มจออยู่)");
            return false;
        }

        return true;
    }

    /// <summary>
    /// UI-2 (2026-11-03): แทนที่ `Closed += async ...` เดิม - MainWindow.xaml.cs เรียกตอนปิดโปรแกรมจริง
    /// (Window.Closed ของตัวเอง) และตอน logout (ก่อนทิ้ง instance นี้แล้วสร้างใหม่รอบ login ถัดไป) ต้อง
    /// idempotent ปลอดภัยถ้าเผลอเรียกซ้ำ (Stop()/-=  ของ .NET ทนเรียกซ้ำได้อยู่แล้วทุกตัว)
    /// </summary>
    public async Task ShutdownAsync()
    {
        if (Window.GetWindow(this) is MainWindow mw)
        {
            mw.SidePanel.Closed -= OnSidePanelClosed;
        }
        if (_hostWindow is not null)
        {
            _hostWindow.StateChanged -= OnHostWindowStateChanged;
            _hostWindow = null;
        }
        DisposeNavMenu();
        ModulesPage.ModulesChanged -= OnModulesChanged;
        _autoRefreshTimer.Stop();
        _auditLogFilterDebounceTimer.Stop();
        SettingsService.Changed -= OnSettingsChanged;
        TimeDisplay.ModeChanged -= OnTimeDisplayModeChanged;
        _labHubClient.ConnectionStateChanged -= OnHubConnectionStateChanged;
        await CloseAllLiveViewSessionsAsync();
        _labHubClient.ClientStatusChanged -= OnClientStatusChangedFromHub;
        _labHubClient.RaiseHandQueueChanged -= OnRaiseHandQueueChangedFromHub;
        ThemeService.ThemeChanged -= UpdateThemeToggleButton;
        await _labHubClient.DisposeAsync();
    }

    /// <summary>UI-2 (2026-11-03): ปุ่ม "ออกจากระบบ" แถบสถานะล่าง - MainWindow.xaml.cs สมัครรับ event
    /// นี้แล้วสลับกลับไปหน้าล็อกอินในหน้าต่างเดิม (ดู ReturnToLoginAsync)</summary>
    public event Action? LogoutRequested;

    /// <summary>UI-13: ถามยืนยันก่อน (กล่องยืนยันมาตรฐานผ่าน DialogHost) แล้วค่อยออกจากระบบ</summary>
    private void LogoutButton_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmWindow.Show("จะออกจากระบบและกลับไปหน้าล็อกอิน", "ออกจากระบบ", Window.GetWindow(this), "ออกจากระบบ"))
        {
            return;
        }

        LogoutRequested?.Invoke();
    }

    /// <summary>
    /// เรียกจาก SignalR background thread ตอนคิวยกมือเปลี่ยน (ยกมือใหม่/ครูกด "ไปช่วยแล้ว"/ล้างคิว) -
    /// Server ส่งคิวทั้งก้อนมาเสมอ (ดู LabHubClient.RaiseHandQueueChanged) toast เฉพาะรายการที่เพิ่งมาใหม่
    /// จริงๆ (เทียบ Id กับคิวเดิมก่อนเขียนทับ) กันไม่ให้ toast ซ้ำตอนแค่ครูกด "ไปช่วยแล้ว" ของคนอื่น
    /// </summary>
    private void OnRaiseHandQueueChangedFromHub(List<RaiseHandQueueEntryDto> queue)
    {
        Dispatcher.Invoke(() =>
        {
            var previousIds = _raiseHandQueue.Select(e => e.Id).ToHashSet();
            foreach (var entry in queue.Where(e => !previousIds.Contains(e.Id)))
            {
                ToastService.Info($"{entry.MachineName} ยกมือ · {entry.Reason}", entry.StudentDisplayText);
            }

            _raiseHandQueue = queue;
            ApplyRaiseHandQueueUi();
            ApplyClientsFilter();
            SyncLiveViewGrid(); // UI-5 (2026-11-04): ป้าย/ตัวกรอง "ยกมือ" ของแท็บ Live View ต้องอัปเดตทันที ไม่ต้องรอรอบ auto-refresh ถัดไป
        });
    }

    /// <summary>ผูก _raiseHandQueue เข้า RaiseHandGrid + หัวข้อ/empty state - เรียกทุกครั้งที่ _raiseHandQueue เปลี่ยน (โหลดครั้งแรก, SignalR push, หลังกด resolve/clear เอง)</summary>
    private void ApplyRaiseHandQueueUi()
    {
        RaiseHandCountText.Text = $"คิวยกมือ ({_raiseHandQueue.Count})";
        RaiseHandGrid.ItemsSource = _raiseHandQueue;
        RaiseHandEmptyText.Visibility = _raiseHandQueue.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void ResolveRaiseHandButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: int entryId }) return;

        var ok = await _apiClient.ResolveRaiseHandAsync(entryId);
        if (ok)
        {
            // อัปเดตทันทีโดยไม่รอ SignalR push กลับมา (เผื่อ hub หลุดอยู่พอดี) - push ที่ตามมาทีหลัง
            // จะเขียนทับด้วยคิวจริงจาก Server อยู่ดี (ดู OnRaiseHandQueueChangedFromHub)
            _raiseHandQueue = _raiseHandQueue.Where(x => x.Id != entryId).ToList();
            ApplyRaiseHandQueueUi();
            ApplyClientsFilter();
            ToastService.Success("ปิดคิวยกมือแล้ว");
        }
        else
        {
            ToastService.Error("ไปช่วยแล้วไม่สำเร็จ - รายการนี้อาจถูกปิดไปแล้วจากเครื่องอื่น");
        }
    }

    private async void ClearRaiseHandQueueButton_Click(object sender, RoutedEventArgs e)
    {
        if (_raiseHandQueue.Count == 0) return;

        var ok = await _apiClient.ClearRaiseHandQueueAsync();
        if (ok)
        {
            _raiseHandQueue = new List<RaiseHandQueueEntryDto>();
            ApplyRaiseHandQueueUi();
            ApplyClientsFilter();
            ToastService.Success("ล้างคิวยกมือทั้งหมดแล้ว");
        }
        else
        {
            ToastService.Error("ล้างคิวไม่สำเร็จ - ต่อ Server ไม่ได้");
        }
    }

    private void OnSettingsChanged(ConsoleSettings settings)
    {
        Dispatcher.Invoke(() => _autoRefreshTimer.Interval = TimeSpan.FromSeconds(settings.Connection.DashboardPollIntervalSeconds));
    }

    /// <summary>
    /// เรียกจาก SignalR background thread ตอนได้ ClientStatusChanged - update item ที่มีอยู่ใน
    /// _allClients ตาม ClientGuid ที่ match แล้วรีเฟรชตารางผ่าน ApplyClientsFilter เดิม
    /// (ไม่สร้าง binding ใหม่ - ใช้ List + ItemsSource reassign แบบเดียวกับที่ LoadAllDataAsync ทำอยู่แล้ว)
    /// </summary>
    private void OnClientStatusChangedFromHub(ClientMachineDto updated)
    {
        Dispatcher.Invoke(() =>
        {
            var existing = _allClients.FirstOrDefault(c => c.ClientGuid == updated.ClientGuid);
            if (existing is not null)
            {
                existing.MachineName = updated.MachineName;
                existing.LastKnownIp = updated.LastKnownIp;
                existing.IsEnabled = updated.IsEnabled;
                existing.LastSeenAt = updated.LastSeenAt;
                existing.RegisteredAt = updated.RegisteredAt;
                existing.PollIntervalOverrideSeconds = updated.PollIntervalOverrideSeconds;
                existing.IsOnline = updated.IsOnline;
            }
            else
            {
                _allClients.Add(updated);
            }

            ApplyClientsFilter();
        });
    }

    /// <summary>
    /// สถานะ enforcement ทั้งห้อง - null = ยังอ่านค่าไม่ได้ ซึ่งต้องต่างจาก "รู้ว่าเปิดอยู่" เสมอ
    /// (ดู RefreshGlobalStateUi) โหลดใหม่ทุกครั้งที่ LoadAllDataAsync ทำงาน เพราะครูอีกคนอาจปิด
    /// ทั้งระบบจาก Online Console อยู่คนละเครื่องกัน
    /// </summary>
    private GlobalStateDto? _globalState;

    private async Task LoadAllDataAsync()
    {
        StatusText.Text = "กำลังโหลดข้อมูล...";
        try
        {
            // M0-3: สวิตช์โมดูลอาจถูก Admin คนอื่นเปลี่ยน - ถามใหม่ทุกรอบ (เบา) เมนูเปลี่ยนเองถ้ามีอะไรต่าง
            await RefreshModulesAsync();

            // อ่านก่อน _allClients เสมอ - ApplyClientsFilter ต้องใช้ค่านี้เติมลง DTO แต่ละตัว
            _globalState = await _apiClient.GetGlobalStateAsync();
            RefreshGlobalStateUi();

            // M0-3: ผู้คุมสอบเข้าถึงได้แค่ /api/clients /api/global /api/raisehand (RolePolicy ฝั่ง Server)
            // - โหลดแค่นั้น ไม่งั้น /api/rooms /api/rules /api/logs ตอบ 403 แล้วแถบหัวฟ้อง "Server ไม่ตอบสนอง" ผิดๆ
            if (_apiClient.IsProctor)
            {
                _allClients = await _apiClient.GetClientsAsync();
                ApplyClientsFilter();
                StatusText.Text = $"อัพเดตล่าสุด: {DateTime.Now:HH:mm:ss}";
                _announcements.Clear(ServerUnreachableKey);
                return;
            }

            _allRooms = await _apiClient.GetRoomsAsync();

            // ก่อน _allClients เสมอ - ApplyClientsFilter ต้องใช้คิวนี้เติม ClientMachineDto.HasRaisedHand
            // (WP4-2, 2026-11-01) เหมือนที่ _globalState ต้องโหลดก่อนเพื่อเติม GlobalEnforcementEnabled
            _raiseHandQueue = ModuleOn("teaching") ? await _apiClient.GetRaiseHandQueueAsync() : new List<RaiseHandQueueEntryDto>();
            ApplyRaiseHandQueueUi();

            _allClients = await _apiClient.GetClientsAsync();
            ApplyClientsFilter();

            _allRules = await _apiClient.GetRulesAsync();
            ApplyRulesFilter();

            _allLogs = await _apiClient.GetLogsAsync();
            ApplyLogsFilter();

            // WP4b (2026-10-30): ข้ามไปเลยถ้าเป็น Teacher - GET /api/admin/users เป็น Admin เท่านั้น
            // (ดู UserEndpoints.cs) เรียกไปจะได้ 403 ซึ่ง GetFromJsonAsync จะโยน exception แล้วพา
            // LoadAllDataAsync ทั้งก้อนเข้า catch ด้านล่างทั้งที่ clients/rules/logs โหลดสำเร็จไปแล้ว -
            // แท็บนี้ถูกซ่อนไว้แล้วด้วย (ApplyRolePermissions) จึงไม่มีอะไรรอข้อมูลนี้อยู่
            if (_apiClient.IsAdmin)
            {
                var users = await _apiClient.GetUsersAsync();
                UsersGrid.ItemsSource = users;
                UsersEmptyText.Visibility = users.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }

            // รอบสอบใหม่ (M1-4): ประกาศบนแถบหัว + badge "สอบ" ของ Live View · ExamRoundsOrNull จับ exception เอง
            // ไม่ให้พา LoadAllDataAsync ทั้งก้อนเข้า catch
            var activeRounds = ModuleOn("exam") ? await LoadActiveExamRoundsAsync() : new List<ExamRoundDto>();
            ApplyExamRoundAnnouncement(activeRounds);
            await RefreshLockStateAsync();
            _liveViewExamClientGuids = await LoadExamClientGuidsAsync(activeRounds);

            // UI-5 (2026-11-04): sync grid ของแท็บ Live View ด้วยทุกรอบ auto-refresh เฉพาะตอนแท็บนี้
            // กำลังแสดงอยู่จริง (SyncLiveViewGrid เองก็เช็คซ้ำอีกชั้น - เช็คที่นี่ก่อนเพื่อข้าม
            // RefreshLiveViewRecentEventsAsync ที่ยิง 3 endpoint เพิ่มถ้าไม่มีใครดูแท็บนี้อยู่)
            if (MainTabControl.SelectedItem == LiveViewTabItem)
            {
                await RefreshLiveViewAsync();
            }

            StatusText.Text = $"อัพเดตล่าสุด: {DateTime.Now:HH:mm:ss}";
            _announcements.Clear(ServerUnreachableKey);
        }
        catch (Exception ex)
        {
            // ไม่ใช่ toast: poll ยิงทุก 2-10 วินาที toast จะเด้งซ้ำไม่หยุด และพอหายไป ปัญหาก็ยังอยู่
            // นี่คือ "สภาพของระบบตอนนี้" จึงขึ้นแถบหัวค้างไว้จนกว่ารอบถัดไปจะโหลดสำเร็จ
            StatusText.Text = "โหลดข้อมูลไม่สำเร็จ";
            ReportServerUnreachable(ex.Message);
        }
    }

    // ==================== ประกาศสถานะของทั้งระบบบนแถบหัว (WP6) ====================

    private readonly AnnouncementCenter _announcements = new();

    private const string GlobalOffKey = "global-off";
    private const string ServerUnreachableKey = "server-unreachable";
    private const string HubReconnectingKey = "hub-reconnecting";
    private const string ExamModeActiveKey = "exam-mode-active";

    private async Task<List<ExamRoundDto>> LoadActiveExamRoundsAsync()
    {
        try
        {
            return (await _apiClient.GetExamRoundsAsync() ?? new()).Where(r => r.State != "Ended").ToList();
        }
        catch (Exception)
        {
            return new List<ExamRoundDto>();
        }
    }

    private async Task<HashSet<string>> LoadExamClientGuidsAsync(List<ExamRoundDto> rounds)
    {
        var set = new HashSet<string>();
        foreach (var r in rounds)
        {
            var live = await _apiClient.GetExamLiveAsync(r.Id);
            if (live is null) continue;
            foreach (var c in live.Clients.Where(c => !c.Removed)) set.Add(c.ClientGuid);
        }
        return set;
    }

    /// <summary>
    /// ขึ้น/ลบประกาศ "มีรอบสอบที่ยังไม่จบ" บนแถบหัว (M1-4 แทนโหมดสอบเดิม) - เรียกทุกรอบ auto-refresh เพราะครูอีกคน
    /// อาจเปิด/จบรอบจากเครื่องอื่นหรือ OnlineConsole · ปุ่มแก้ = จบรอบ (ผ่าน /api/exam-control)
    /// </summary>
    private void ApplyExamRoundAnnouncement(List<ExamRoundDto> rounds)
    {
        if (rounds.Count == 0)
        {
            _announcements.Clear(ExamModeActiveKey);
            return;
        }

        // P2-C1: โชว์ 2 รอบแรก + "และอีก N รอบ" (เดิมต่อชื่อทุกรอบจนยาวเกินแถบ ข้อความโดนตัดกลางประโยค)
        var text = string.Join(", ", rounds.Take(2).Select(r => $"{r.Title} ({(r.State == "Lobby" ? "รอเริ่ม" : "กำลังสอบ")})"))
            + (rounds.Count > 2 ? $" และอีก {rounds.Count - 2} รอบ" : "");
        _announcements.Set(new Announcement
        {
            Key = ExamModeActiveKey,
            Severity = AnnouncementSeverity.Info,
            Title = $"รอบสอบกำลังทำงาน: {text}",
            Detail = "เครื่องในรอบสอบถูกล็อกให้ใช้ได้เฉพาะโปรแกรมสอบ · จบรอบที่หน้า คุมสอบ",
            FixText = "จบรอบสอบ",
            Fix = async () =>
            {
                foreach (var r in rounds)
                {
                    await _apiClient.EndExamRoundAsync(r.Id);
                }
                ToastService.Info("จบรอบสอบแล้ว");
                await LoadAllDataAsync();
            }
        });
    }

    private void ReportServerUnreachable(string reason)
    {
        _announcements.Set(new Announcement
        {
            Key = ServerUnreachableKey,
            Severity = AnnouncementSeverity.Danger,
            Title = "เชื่อมต่อ Server ไม่ได้ - กำลังลองใหม่อัตโนมัติ ข้อมูลบนจออาจไม่ใช่ล่าสุด",
            Detail = reason,
            FixText = "ลองใหม่ตอนนี้",
            Fix = async () => await LoadAllDataAsync()
        });
    }

    /// <summary>
    /// SignalR (การอัปเดตสด) หลุด/ต่อกลับ - เรียกจาก background thread ของ LabHubClient
    /// ระดับ "ข้อมูล" ไม่ใช่ "เตือน": ตารางยังอัปเดตต่อผ่าน poll ตามปกติ สิ่งที่หายไปคือความไว
    /// และ Live View/ดูโปรแกรมที่เปิดอยู่ ซึ่งต้องพึ่ง SignalR
    /// </summary>
    private void OnHubConnectionStateChanged(bool connected)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (connected)
            {
                _announcements.Clear(HubReconnectingKey);
                return;
            }

            _announcements.Set(new Announcement
            {
                Key = HubReconnectingKey,
                Severity = AnnouncementSeverity.Info,
                Title = "การอัปเดตสดหลุด กำลังเชื่อมต่อใหม่ - ตารางยังรีเฟรชตามรอบปกติ",
                Detail = "ระหว่างนี้ ดูหน้าจอ / Live View / ดูโปรแกรมที่เปิดอยู่ อาจรอนานหรือไม่ตอบ"
            });
        });
    }

    // ProgramControlButton_Click / WebsiteControlButton_Click เคยเปิดหน้าต่างลอยตรงนี้ - ตอนนี้เป็น
    // หน้าใน sidebar (ProgramReviewPage / WebsiteControlPage) แล้ว (WP6)

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        await LoadAllDataAsync();
    }

    /// <summary>
    /// ตั้งค่า gate ทั้งห้องแบบระบุค่าตรงๆ - การปิดต้องยืนยันก่อน (มีผลทุกเครื่องพร้อมกัน)
    /// ส่วนการเปิดกลับไม่ต้องถาม เพราะนั่นคือการกู้คืนจากสถานะที่ทำให้ทั้งห้องไม่บังคับใช้กฎ
    /// </summary>
    private async Task SetGlobalEnforcementAsync(bool enabled)
    {
        if (!enabled && !ConfirmWindow.Show(
                "กฎทั้งหมดจะหยุดทำงานบนทุกเครื่องในห้องแล็บพร้อมกัน จนกว่าจะเปิดกลับ - "
                    + "การเปิด/ปิด enforcement รายเครื่องจะไม่มีผลใดๆ ตลอดช่วงที่ปิดอยู่",
                "ปิดการบังคับใช้ทั้งระบบ?", Window.GetWindow(this), "ปิดทั้งระบบ", danger: true))
        {
            return;
        }

        var success = await _apiClient.SetGlobalEnabledAsync(enabled);
        if (success)
        {
            ToastService.Success(enabled ? "เปิดการบังคับใช้ทั้งระบบแล้ว" : "ปิดการบังคับใช้ทั้งระบบแล้ว");
        }
        else
        {
            ToastService.Error("เปลี่ยนการบังคับใช้ทั้งระบบไม่สำเร็จ");
        }

        // โหลดใหม่ทั้งชุดเสมอ ไม่ใช่แค่เดาค่าใหม่ลง _globalState เอง - แถบเตือนกับคอลัมน์
        // ENFORCEMENT ต้องสะท้อนสิ่งที่ Server ตอบจริง ไม่ใช่สิ่งที่ Console เพิ่งกดไป
        await LoadAllDataAsync();
    }

    /// <summary>
    /// ขึ้น/ลบประกาศ "ปิดการบังคับใช้ทั้งระบบ" บนแถบหัวตาม _globalState
    ///
    /// _globalState เป็น null (อ่านค่าไม่ได้ เช่น Server เวอร์ชันเก่าที่ยังไม่มี GET /api/global)
    /// ไม่ขึ้นประกาศ - ขึ้นเตือนว่า "ปิดอยู่" ทั้งที่ยังไม่รู้ว่าปิดจริงไหม แย่กว่าไม่ขึ้นเลย
    /// (ปุ่มบนแถบคำสั่งของ Clients จะขึ้นว่า "อ่านค่าไม่ได้" ให้เห็นแทน)
    /// </summary>
    private void RefreshGlobalStateUi()
    {
        if (_globalState is { IsEnabled: false })
        {
            // ปุ่มแก้อยู่บนแถบหัวที่เห็นจากทุกหน้า (ไม่ใช่แค่แท็บ Clients) - ดูเหตุผลในหัวแถบใน XAML
            _announcements.Set(new Announcement
            {
                Key = GlobalOffKey,
                Severity = AnnouncementSeverity.Warning,
                Title = "ปิดการบังคับใช้ทั้งระบบอยู่ - กฎทั้งหมดหยุดทำงานบนทุกเครื่อง",
                Detail = "กฎทั้งหมดหยุดทำงานบนทุกเครื่องในห้อง แม้เครื่องนั้นจะขึ้น ENABLED ก็ตาม",
                FixText = "เปิดการบังคับใช้กลับ",
                Fix = async () => await SetGlobalEnforcementAsync(true)
            });
        }
        else
        {
            _announcements.Clear(GlobalOffKey);
        }

        // ปุ่มบอก "สิ่งที่จะเกิดถ้ากด" ไม่ใช่ "สถานะตอนนี้" - ปุ่มที่เขียนว่า Toggle เฉย ๆ คือครึ่งหนึ่ง
        // ของบั๊กเดิมปี 2026-09-04 ที่ครูไม่รู้ว่า gate เปิดหรือปิดอยู่
        //
        // ระหว่างที่ยังอ่านค่าไม่ได้ (_globalState == null เช่น ตอน Server ล่ม) ปุ่มถูกปิดไว้ ไม่ใช่เดา
        // ว่าเปิดอยู่ - เดาผิดแล้วครูกดหนึ่งครั้งอาจกลายเป็นปิดกฎทั้งห้องโดยไม่ได้ตั้งใจ
        if (_globalState is null)
        {
            GlobalEnforcementButton.Content = "การบังคับใช้ทั้งระบบ: อ่านค่าไม่ได้";
            GlobalEnforcementButton.IsEnabled = false;
            return;
        }

        GlobalEnforcementButton.IsEnabled = true;
        GlobalEnforcementButton.Content = _globalState.IsEnabled
            ? "ปิดการบังคับใช้ทั้งระบบ"
            : "เปิดการบังคับใช้ทั้งระบบ";
        GlobalEnforcementButton.ToolTip = _globalState.IsEnabled
            ? "ตอนนี้บังคับใช้กฎอยู่ทั้งห้อง - กดเพื่อปิดทั้งระบบ (จะถามยืนยันก่อน)"
            : "ตอนนี้ปิดการบังคับใช้อยู่ทั้งห้อง กฎไม่ทำงานเลยแม้เครื่องจะขึ้น ENABLED - กดเพื่อเปิดกลับ";
        GlobalEnforcementButton.Style = (Style)FindResource(
            _globalState.IsEnabled ? "ButtonSecondary" : "ButtonPrimary");
    }

    /// <summary>
    /// สวิตช์ gate ทั้งห้องบนแถบคำสั่งของแท็บ Clients - อยู่คู่กับ BROADCAST เพราะทั้งคู่คือ
    /// "สิ่งที่ทำกับทั้งห้อง" และทำได้โดยไม่ต้องเลือกเครื่องก่อน
    ///
    /// ยังคงปุ่ม "เปิดกลับ" บนแบนเนอร์เตือนไว้ด้วย ไม่ใช่ของซ้ำซ้อน: แบนเนอร์อยู่บนแถบบนซึ่งเห็นจาก
    /// ทุกแท็บ ส่วนปุ่มนี้อยู่เฉพาะแท็บ Clients - ถ้ามีแต่ปุ่มนี้ คนที่ค้างอยู่แท็บอื่นจะเห็นคำเตือน
    /// แต่กดแก้ไม่ได้ ซึ่งเป็นบั๊กเดิมเป๊ะ ๆ (12d774a "visible and reachable") แบนเนอร์เปิดได้ทางเดียว
    /// (เปิดกลับ) ส่วนปุ่มนี้สลับได้สองทาง
    /// </summary>
    private async void GlobalEnforcementButton_Click(object sender, RoutedEventArgs e)
    {
        if (_globalState is not { } state)
        {
            return;
        }

        await SetGlobalEnforcementAsync(!state.IsEnabled);
    }

    // SettingsMenuButton_Click (เมนูเฟือง Settings.../About...) ถูกแทนด้วยหน้า "ตั้งค่า" ใน sidebar (WP6)
    // ทางเข้า About ย้ายไปอยู่ท้ายหน้าตั้งค่า

    /// <summary>
    /// UI-4 (2026-11-04): แถบคำสั่งของ Clients เคยมี 7 ปุ่มเต็มแถว (toggle + 6 action) จนล้นในจอเล็ก -
    /// เหลือ 3 ปุ่มที่ใช้บ่อยสุดแสดงตรง (toggle enforcement / คำสั่งทั้งเครื่อง / ส่งข้อความ) ที่เหลือ
    /// 4 ปุ่มย้ายเข้าเมนูนี้ - handler ของแต่ละรายการข้างใน (MoreActions_*_Click) แค่ปิด popup แล้วเรียก
    /// handler เดิมต่อ (OpenExamModeButton_Click ฯลฯ) ไม่มี logic ใหม่ ลดความเสี่ยง regression
    /// </summary>
    private void ClientsMoreActionsButton_Click(object sender, RoutedEventArgs e) =>
        ClientsMoreActionsPopup.IsOpen = true;

    private void MoreActions_OpenUrlProgram_Click(object sender, RoutedEventArgs e)
    {
        ClientsMoreActionsPopup.IsOpen = false;
        OpenUrlProgramButton_Click(sender, e);
    }

    private void MoreActions_Files_Click(object sender, RoutedEventArgs e)
    {
        ClientsMoreActionsPopup.IsOpen = false;
        FilesButton_Click(sender, e);
    }

    private void MoreActions_ScreenBroadcast_Click(object sender, RoutedEventArgs e)
    {
        ClientsMoreActionsPopup.IsOpen = false;
        ScreenBroadcastButton_Click(sender, e);
    }

    /// <summary>
    /// UI-3c (2026-11-03): เดิมเป็น ShowDialog (modal) แล้วอ่านผลหลังปิดตรงๆ - ตอนนี้ ActionPanelWindow
    /// เป็น UserControl ใน SidePanelHost จึงต้องรอ <see cref="ActionPanelWindow.Closed"/> ยิงก่อน แล้ว
    /// ค่อยอ่าน DataChanged/PendingReport/ViewScreenRequested/ฯลฯ ต่อ - ตรรกะเดียวกับโค้ดเดิมทุกประการ
    /// แค่เปลี่ยนจุดเรียกจาก "หลัง ShowDialog() คืนค่า" เป็น "หลัง event ยิง"
    ///
    /// หน้า report (ActionReportWindow) ย้ายไปใช้ DialogHost (dialog ใหญ่ตาม roadmap UI-3c) - ลอยทับ
    /// SidePanel ของ ActionPanel ได้ (ปิด panel แล้วก็เปิดทับแทนที่พอดี ไม่ซ้อนกันเพราะ ActionPanel ปิด
    /// ไปแล้วตอนนี้) ต่างจากเดิมที่เป็น Window แยกที่ย่อ/บังไว้หลัง Dashboard ได้ - ตอนนี้ DialogHost
    /// บังทั้งจอไว้ (modal) จึงไม่มี "ซ่อนอยู่หลัง Dashboard" ให้ toast พาไปหาอีกต่อไป (ตัดทางลัดนั้นออก)
    /// </summary>
    private async void OnActionPanelClosed(ActionPanelWindow panel, bool keepSidePanelOpen = false)
    {
        // P2-C2: อ่านผลทั้งหมดก่อนเสมอ แล้วค่อยเคลียร์ (โหมดฝังในแผงข้างคงเปิดค้างหลังสั่ง - ResetResult ล้างค่า
        // ไม่ให้กดปุ่มถัดไปแล้วเปิดหน้ารายงาน/dialog ของครั้งก่อนซ้ำ)
        var dataChanged = panel.DataChanged;
        var pendingReport = panel.PendingReport;
        var viewScreen = panel.ViewScreenRequested;
        var viewProcesses = panel.ViewProcessesRequested;
        var viewPending = panel.ViewPendingCommandsRequested;

        if (keepSidePanelOpen)
        {
            panel.ResetResult();
        }
        else
        {
            (Window.GetWindow(this) as MainWindow)?.SidePanel.Close();
        }

        if (pendingReport is not null && Window.GetWindow(this) is MainWindow mainWindow)
        {
            // ส่ง LabHubClient ตัวเดิมของ Dashboard เข้าไปใช้ต่อ (join group "console" ไว้แล้ว)
            // ไม่เปิด connection ใหม่ให้เปลือง - หน้า report unsubscribe ตัวเองตอนปิด
            var report = new ActionReportWindow(_apiClient, _labHubClient, pendingReport);
            report.CloseRequested += () => mainWindow.DialogHost.CloseTop(null);
            mainWindow.DialogHost.Push(report, _ => { });

            ToastService.Info($"ส่งคำสั่ง \"{pendingReport.ActionLabel}\" ไป {pendingReport.Rows.Count} เครื่อง");
        }

        if (dataChanged)
        {
            await LoadAllDataAsync();
        }

        if (viewScreen is not null)
        {
            await OpenLiveViewFullscreenAsync(viewScreen);
        }

        if (viewProcesses is not null)
        {
            OpenRunningProcessesDialog(viewProcesses);
        }

        if (viewPending is not null)
        {
            OpenPendingCommandsDialog(viewPending);
        }
    }

    private async void ToggleRuleButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: int ruleId })
        {
            var rule = _allRules.FirstOrDefault(r => r.Id == ruleId);
            var success = await _apiClient.ToggleRuleAsync(ruleId);
            if (success)
            {
                // บอกผลที่เกิดจริง ไม่ใช่ "Toggle สำเร็จ" (console-ui-notes §5.1)
                ToastService.Success(rule is null
                    ? "เปลี่ยนสถานะกฎแล้ว"
                    : rule.IsEnabled ? $"ปิดใช้กฎ \"{rule.Name}\" แล้ว" : $"เปิดใช้กฎ \"{rule.Name}\" แล้ว");
            }
            else
            {
                ToastService.Error("เปลี่ยนสถานะกฎไม่สำเร็จ");
            }
            await LoadAllDataAsync();
        }
    }

    private async void DeleteRuleButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: int ruleId })
        {
            // ต้องพิมพ์ชื่อกฎให้ตรงก่อนถึงจะลบได้ - ลบกฎเป็นหนึ่งในสองอย่างในแอปนี้ที่เอาคืนไม่ได้จริง ๆ
            // (อีกอย่างคือลบผู้ใช้) และแถวในตารางกฎหน้าตาคล้ายกันมากจนกดผิดแถวได้ง่าย การพิมพ์ชื่อบังคับ
            // ให้ต้องอ่านก่อนว่ากำลังลบตัวไหนอยู่ ไม่ใช่แค่กดผ่านกล่องยืนยันอีกกล่อง
            var ruleName = _allRules.FirstOrDefault(r => r.Id == ruleId)?.Name;
            var confirmed = string.IsNullOrWhiteSpace(ruleName)
                ? ConfirmWindow.Show("ยืนยันการลบกฎนี้? การกระทำนี้ย้อนกลับไม่ได้", "ยืนยันการลบ", Window.GetWindow(this), danger: true)
                : ConfirmWindow.ShowWithTypeToConfirm(
                    $"กำลังจะลบกฎ \"{ruleName}\" ออกจากระบบถาวร การกระทำนี้ย้อนกลับไม่ได้",
                    "ยืนยันการลบกฎ", ruleName, Window.GetWindow(this), "ลบกฎนี้");
            if (!confirmed)
            {
                return;
            }

            var success = await _apiClient.DeleteRuleAsync(ruleId);
            if (success)
            {
                ToastService.Success(string.IsNullOrWhiteSpace(ruleName) ? "ลบกฎแล้ว" : $"ลบกฎ \"{ruleName}\" แล้ว");
            }
            else
            {
                ToastService.Error("ลบกฎไม่สำเร็จ");
            }
            await LoadAllDataAsync();
        }
    }

    private async void AddRuleButton_Click(object sender, RoutedEventArgs e)
    {
        // UI-3b (2026-11-03): ฝังใน DialogHost ของ MainWindow ผ่าน AddEditRuleWindow.ShowViaHost แทน
        // Window.ShowDialog() เดิม (AddEditRuleWindow กลายเป็น UserControl แล้ว)
        var dialog = new AddEditRuleWindow(_apiClient);
        if (await AddEditRuleWindow.ShowViaHost(Window.GetWindow(this), dialog))
        {
            ToastService.Success("เพิ่มกฎแล้ว");
            await LoadAllDataAsync();
        }
    }

    private async void EditRuleButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: RuleDto rule })
        {
            var dialog = new AddEditRuleWindow(_apiClient, rule);
            if (await AddEditRuleWindow.ShowViaHost(Window.GetWindow(this), dialog))
            {
                ToastService.Success($"แก้ไขกฎ \"{rule.Name}\" แล้ว");
                await LoadAllDataAsync();
            }
        }
    }

    /// <summary>M0-2: ตัวเลือก "ผู้คุมสอบเห็นรอบไหน" ใช้ได้เฉพาะเมื่อเลือกบทบาทผู้คุมสอบ</summary>
    private void NewUserRoleCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NewUserScopeCombo is null) return;
        NewUserScopeCombo.IsEnabled = (NewUserRoleCombo.SelectedItem as ComboBoxItem)?.Tag as string == "2";
    }

    private async void AddUserButton_Click(object sender, RoutedEventArgs e)
    {
        var username = NewUserUsernameBox.Text.Trim();
        var password = NewUserPasswordBox.Password;
        var displayName = NewUserDisplayNameBox.Text.Trim();
        // Tag ของ ComboBoxItem เก็บค่า enum AdminRole เป็น string ("0"/"1") - เลือกไม่ได้เลย (เช่น
        // ตอน reset form) ก็ fallback เป็น Admin=0 เหมือนที่ Server ทำถ้า field นี้ไม่ส่งมา
        var role = (NewUserRoleCombo.SelectedItem as ComboBoxItem)?.Tag is string roleTag && int.TryParse(roleTag, out var parsedRole)
            ? parsedRole
            : 0;

        if (string.IsNullOrEmpty(username) || string.IsNullOrEmpty(password))
        {
            ToastService.Error("กรุณากรอก Username และ Password");
            return;
        }

        if (password.Length < 8)
        {
            ToastService.Error("Password ต้องมีความยาวอย่างน้อย 8 ตัวอักษร");
            return;
        }

        var proctorScope = (NewUserScopeCombo.SelectedItem as ComboBoxItem)?.Tag is string scopeTag && int.TryParse(scopeTag, out var parsedScope)
            ? parsedScope
            : 0;
        DateTimeOffset? expiresAt = null;
        if (NewUserExpiryCheck.IsChecked == true)
        {
            if (!DateTime.TryParseExact(NewUserExpiryBox.Text.Trim(), "yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var localExpiry))
            {
                ToastService.Error("วันหมดอายุต้องอยู่ในรูปแบบ yyyy-MM-dd HH:mm (เช่น 2026-11-12 17:00)");
                return;
            }
            expiresAt = new DateTimeOffset(DateTime.SpecifyKind(localExpiry, DateTimeKind.Local));
        }

        var (success, message) = await _apiClient.CreateUserAsync(username, password, displayName, role, expiresAt, role == 2 ? proctorScope : 0);
        ShowResultToast(success, message);

        if (success)
        {
            NewUserExpiryCheck.IsChecked = false;
            NewUserUsernameBox.Clear();
            NewUserPasswordBox.Clear();
            NewUserDisplayNameBox.Clear();
            NewUserRoleCombo.SelectedIndex = 0;
        }

        await LoadAllDataAsync();
    }

    /// <summary>WP4b (2026-10-30) - เจ้าของบัญชีแก้เองได้ Admin แก้ให้คนอื่นได้ (Server ตัดสิน ปุ่มนี้
    /// เปิดให้ทุกแถวเสมอเพราะแท็บนี้ Admin-only อยู่แล้ว - ดู ApplyRolePermissions)</summary>
    private async void EditDisplayNameButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: UserDto user })
        {
            // UI-3b (2026-11-03): ฝังใน DialogHost ของ MainWindow - EditDisplayNameWindow กลายเป็น
            // UserControl แล้ว เปิดได้จาก DashboardWindow เท่านั้น (ไม่มี owner อื่น) จึงไม่ต้องมี
            // ShowViaHost fallback เหมือน AddEditRuleWindow
            var mainWindow = (MainWindow)Window.GetWindow(this)!;
            var editWindow = new EditDisplayNameWindow(user.Username, user.DisplayName);
            editWindow.ResultChosen += r => mainWindow.DialogHost.CloseTop(r);
            var result = await mainWindow.DialogHost.ShowAsync<bool>(editWindow);

            if (result && !string.IsNullOrEmpty(editWindow.NewDisplayName))
            {
                var (success, message) = await _apiClient.UpdateDisplayNameAsync(user.Id, editWindow.NewDisplayName);
                ShowResultToast(success, message);
                await LoadAllDataAsync();
            }
        }
    }

    /// <summary>WP4b (2026-10-30) - Admin เท่านั้น (ปุ่มนี้ disable ไว้แล้วสำหรับ built-in account ในตาราง
    /// ด้วย DataTrigger - ดู DashboardWindow.xaml) Server เป็นคนกันบัญชี built-in และ Admin คนสุดท้ายจริง</summary>
    private async void ChangeUserRoleButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: UserDto user })
        {
            // UI-3b (2026-11-03): ฝังใน DialogHost ของ MainWindow
            var mainWindow = (MainWindow)Window.GetWindow(this)!;
            var roleWindow = new ChangeUserRoleWindow(user);
            roleWindow.ResultChosen += r => mainWindow.DialogHost.CloseTop(r);
            var result = await mainWindow.DialogHost.ShowAsync<bool>(roleWindow);

            if (result)
            {
                var roleChanged = roleWindow.NewRole != (user.Role switch { "Teacher" => 1, "Proctor" => 2, _ => 0 });
                var success = true;
                var message = "บันทึกสำเร็จ";
                if (roleChanged)
                {
                    (success, message) = await _apiClient.UpdateUserRoleAsync(user.Id, roleWindow.NewRole);
                }
                if (success)
                {
                    // M0-2: วันหมดอายุ + ตัวเลือกผู้คุมสอบ (ส่งทุกครั้ง - ค่าเดิมก็ส่งซ้ำได้ไม่เสียหาย)
                    (success, message) = await _apiClient.UpdateUserAccessAsync(user.Id, roleWindow.NewExpiresAt,
                        roleWindow.NewRole == 2 ? roleWindow.NewProctorScope : 0);
                }
                ShowResultToast(success, message);
                await LoadAllDataAsync();
            }
        }
    }

    private async void DeleteUserButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: int userId })
        {
            // เหตุผลเดียวกับการลบกฎ - ชื่อผู้ใช้ที่ต้องพิมพ์ดึงมาจากแถวที่กด ไม่ใช่จากที่อื่น
            var userName = (UsersGrid.ItemsSource as IEnumerable<UserDto>)?.FirstOrDefault(u => u.Id == userId)?.Username;
            var confirmed = string.IsNullOrWhiteSpace(userName)
                ? ConfirmWindow.Show("ยืนยันการลบ user นี้? การกระทำนี้ย้อนกลับไม่ได้", "ยืนยันการลบ", Window.GetWindow(this), danger: true)
                : ConfirmWindow.ShowWithTypeToConfirm(
                    $"กำลังจะลบผู้ใช้ \"{userName}\" ออกจากระบบถาวร การกระทำนี้ย้อนกลับไม่ได้",
                    "ยืนยันการลบผู้ใช้", userName, Window.GetWindow(this), "ลบผู้ใช้นี้");
            if (!confirmed)
            {
                return;
            }

            var (success, message) = await _apiClient.DeleteUserAsync(userId);
            ShowResultToast(success, message);
            await LoadAllDataAsync();
        }
    }

    private void ClientsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // UI-13: แถบ "เลือก N เครื่อง" ในแถบคำสั่งถูกยุบรวมเข้าแผงขวาแล้ว (P1-C: เลือก 2+ เครื่อง = เนื้อหา "เลือกแล้ว N เครื่อง"
        // ของแผงขวาตัวเดียว - ดู ShowInspectorMulti) แผงลอยทับตาราง ไม่ดันตารางเหมือนแถบเดิมที่เคยทำให้คลิกพลาด
        UpdateClientInspector();
    }

    // ==================== แผงรายละเอียดเครื่องฝั่งขวา (2026-09-09) ====================

    /// <summary>
    /// เครื่องที่แผงขวากำลังแสดงอยู่ - เก็บไว้เองแทนที่จะอ่าน ClientsGrid.SelectedItem ตอนกดปุ่ม
    /// เพราะ auto-refresh ทุก 2 วิสร้าง DTO ชุดใหม่แล้วผูกเข้าตารางใหม่ทั้งหมด ระหว่างที่แผงยังเปิดค้าง
    /// อยู่ ถ้าอ่านสด ๆ ตอนกดอาจได้ instance คนละตัวกับที่ผู้ใช้เห็นอยู่ตรงหน้า
    /// </summary>
    private ClientMachineDto? _inspectedClient;

    /// <summary>ความกว้างของแผงตอนกางเต็ม / ตอนหุบเหลือแถบแคบ</summary>
    private const double InspectorExpandedWidth = 340;
    private const double InspectorCollapsedWidth = 48;

    /// <summary>
    /// ผู้ใช้หุบแผงไว้หรือไม่ - จำไว้ข้ามการเลือกเครื่อง (หุบไว้เพื่อดูคอลัมน์ขวาของตาราง แล้วคลิกไล่ดู
    /// ทีละเครื่อง แผงไม่ควรเด้งกางกลับมาบังทุกครั้งที่คลิก) แต่ไม่จำข้ามการเปิดโปรแกรม
    /// </summary>
    private bool _inspectorCollapsed;

    /// <summary>
    /// UI-3c (2026-11-03): ไม่ null = SidePanelHost ตอนนี้กำลังแสดง sub-view ตัวหนึ่งของ
    /// ClientSettings/RunningProcesses/PendingCommands/RuleOverrides/ActionPanel อยู่ (แทนที่
    /// ClientInspector ธรรมดาชั่วคราว) - เก็บเป็น delegate ที่ "เปิดใหม่ให้เครื่องที่ระบุ" เพื่อให้
    /// สลับเครื่องได้โดยไม่ต้องปิดแผงก่อน (ดู UpdateClientInspector) - เคลียร์เป็น null ตอน
    /// SidePanel.Closed ยิง (ดู ShowInSidePanel)
    /// </summary>
    private System.Action<ClientMachineDto>? _activeSidePanelReopen;

    /// <summary>
    /// P1-C: true = แผงขวา (ClientInspector ตัวเดียว) กำลังแสดงเนื้อหาแบบ "เลือกแล้ว N เครื่อง" (เลือก 2+ เครื่อง) -
    /// เนื้อหาเปลี่ยนตามการเลือกทันทีในที่เดิม ไม่ปิด/เปิดแผงใหม่ (เลิกใช้แผงคำสั่งหมู่ ActionPanel ที่เคยแยกมา)
    /// </summary>
    private bool _inspectorMulti;

    /// <summary>รายชื่อเครื่องที่เลือก (รวม GUID) ที่ชิปในแผงแสดงอยู่ - สร้างชิปใหม่เฉพาะตอนชุดที่เลือกเปลี่ยนจริง</summary>
    private string _inspectorMultiKey = string.Empty;

    /// <summary>
    /// UI-13: true = sub-view ที่เปิดอยู่เป็นแผง "คำสั่ง (ทุกเครื่อง)" ซึ่งไม่ผูกกับการเลือก - เลือก 2+ เครื่อง
    /// ต้องไม่ไปแทนที่ด้วยแผง "เลือก N เครื่อง"
    /// </summary>
    private bool _sidePanelPinned;

    /// <summary>
    /// UI-13: true ระหว่าง ApplyClientsFilter ผูก ItemsSource ใหม่แล้วเลือกแถวเดิมกลับทีละแถว (ยิง
    /// SelectionChanged 0,1,2,... ติดกัน) - ข้าม UpdateClientInspector ระหว่างนั้น แล้วเรียกครั้งเดียวตอนจบ
    /// ไม่งั้นแผงเลือกหลายเครื่องจะสลับเป็น inspector ชั่วขณะทุกรอบ refresh (เสีย focus + กระพริบ)
    /// </summary>
    private bool _reloadingSelection;

    /// <summary>
    /// UI-3c (2026-11-03): เปิด sub-view ตัวหนึ่งใน MainWindow.SidePanel แทนที่ ClientInspector
    /// ชั่วคราว (ซ่อน ClientInspector ไว้ก่อน คืนกลับตอนแผงปิด) - <paramref name="reopen"/> ใช้ตอน
    /// สลับเครื่องขณะแผงเปิดอยู่ (เรียกซ้ำด้วยเครื่องใหม่ แทนการปิดแผงแล้วกลับไปโชว์ inspector เฉยๆ)
    /// </summary>
    private void ShowInSidePanel(FrameworkElement content, System.Action<ClientMachineDto> reopen, double panelWidth = 360,
        bool pinned = false)
    {
        if (Window.GetWindow(this) is not MainWindow mainWindow)
        {
            return;
        }

        _activeSidePanelReopen = reopen;
        _inspectorMulti = false;
        _sidePanelPinned = pinned;
        ClientInspector.Visibility = Visibility.Collapsed;
        ApplyClientsPageReserve();
        // UI3C-FIX (ตรวจด้วย input จริงแล้วพบจริง 2026-11-03): ความกว้างของ content (Border
        // Style="Card" Width=... ในแต่ละ XAML) ต้องตรงกับ PanelWidth ของ SidePanelHost เป๊ะ ไม่งั้น
        // content ที่กว้างกว่า (เช่น RunningProcesses 520) จะล้นออกนอกแผง/นอกหน้าต่างไปเลย เพราะ
        // SidePanelHost เลื่อน slot ความกว้าง PanelWidth เข้ามาเท่านั้น ไม่ได้ auto-fit ตาม content
        mainWindow.SidePanel.PanelWidth = panelWidth;
        mainWindow.SidePanel.Show(content);
    }

    /// <summary>ปิด sub-view ของ SidePanel (ถ้าเปิดอยู่) แล้วคืนกลับไปโชว์ ClientInspector ปกติ - เรียก
    /// จาก MainWindow.SidePanel.Closed (ต่อครั้งเดียวตอน login - ดู constructor)</summary>
    private void OnSidePanelClosed()
    {
        _activeSidePanelReopen = null;
        _sidePanelPinned = false;

        // UI-13: แผง "เลือกแล้ว N เครื่อง" ถูกปิดจากข้างนอก (Esc ในแผง) = เลิกเลือกด้วย ไม่งั้นเปิดกลับมาเองทันที
        // (ออกจากแท็บ Clients ไม่นับ - เก็บการเลือกไว้ กลับมาแล้วแผงเปิดให้ใหม่)
        var wasMulti = _inspectorMulti;
        _inspectorMulti = false;
        if (wasMulti && ReferenceEquals(MainTabControl.SelectedItem, ClientsTabItem))
        {
            ClientsGrid.UnselectAll();
            UpdateToastOffset();
            return;
        }

        UpdateClientInspector();
    }

    /// <summary>UI3C-FIX (2026-11-03): ดู comment ใน UpdateClientInspector - เรียกจาก Dispatcher queue
    /// หลังจาก selection "นิ่ง" แล้วเท่านั้น (ApplyClientsFilter เคลียร์แล้ว reselect เสร็จหมดก่อน
    /// callback นี้จะได้รัน) ถ้ายังมี 1 เครื่องถูกเลือกอยู่จริง (แค่ transient ตอน reload ไม่ใช่ครูเลิก
    /// เลือกจริง) ก็เปิด sub-view เดิมต่อด้วยเครื่องนั้น ไม่ปิดอะไรทั้งนั้น</summary>
    private void ReconcileSidePanelAfterSelectionSettled()
    {
        // UI-11: ใช้กับทั้ง sub-view และ ClientInspector ธรรมดา (เดิมเฉพาะ sub-view) - selection นิ่งแล้ว
        // ถ้ายัง 1 เครื่อง = แค่ refresh ผ่านทางเดียวกับปกติ (เครื่องเดิมไม่เปิดซ้ำ ดู UpdateClientInspector)
        if (!ReferenceEquals(MainTabControl.SelectedItem, ClientsTabItem))
        {
            return;
        }

        var selected = ClientsGrid.SelectedItems.Cast<ClientMachineDto>().ToList();
        if (selected.Count >= 1)
        {
            UpdateClientInspector();
            return;
        }

        // เลือก 0 เครื่องจริงๆ หลังรอแล้ว (ครูเลิกเลือก) - ปิดแผง
        _activeSidePanelReopen = null;
        _inspectorMulti = false;
        _sidePanelPinned = false;
        _inspectedClient = null;
        ClientInspector.Visibility = Visibility.Collapsed;
        ApplyClientsPageReserve();
        if (Window.GetWindow(this) is MainWindow mw)
        {
            mw.SidePanel.Close();
        }

        UpdateToastOffset();
    }

    /// <summary>
    /// แผงข้อมูลเครื่องแสดงเมื่อเลือก "เครื่องเดียว" เท่านั้น - เลือกหลายเครื่องคือคนละโหมด (สั่งงานหมู่)
    /// ซึ่งมีแถบเลือกด้านบนรับหน้าที่อยู่แล้ว การโชว์รายละเอียดของเครื่องใดเครื่องหนึ่งตอนเลือก 7 เครื่อง
    /// จะทำให้เข้าใจผิดว่าคำสั่งจะไปลงที่เครื่องนั้นเครื่องเดียว
    ///
    /// แผงทับอยู่บนตาราง (WP6) การโผล่/หายจึงไม่ทำให้ตารางขยับ - ดูหัวข้อใน XAML
    /// </summary>
    private void UpdateClientInspector()
    {
        // inspector เป็นของแท็บ Clients เท่านั้น - แท็บอื่น (เช่น Live View ที่ใช้ SidePanel ของตัวเองกับ
        // แผงคำสั่งหลายเครื่อง) ห้ามไปเปิด/ปิดแผงแทน (MainTabControl_SelectionChanged ปิดให้ตอนออกแท็บแล้ว)
        if (!ReferenceEquals(MainTabControl.SelectedItem, ClientsTabItem) || _reloadingSelection)
        {
            return;
        }

        var selected = ClientsGrid.SelectedItems.Cast<ClientMachineDto>().ToList();

        // P1-C: เลือก 2+ เครื่อง = แผงขวาตัวเดียวกัน แต่เนื้อหาเป็น "เลือกแล้ว N เครื่อง" (ทับตาราง ตารางยังคลิกเพิ่ม/ลดเครื่องได้)
        if (selected.Count >= 2)
        {
            ShowInspectorMulti(selected);
            return;
        }

        if (selected.Count != 1)
        {
            // UI3C-FIX (ตรวจด้วย input จริงแล้วพบจริง 2026-11-03): ApplyClientsFilter (auto-refresh
            // ทุก ~10 วิ) ตั้ง ClientsGrid.ItemsSource ใหม่ทั้งก้อนแล้วค่อย SelectedItems.Add กลับตาม Id
            // เดิม - ทั้งสองขั้นยิง SelectionChanged แยกกัน "0 เลือก" ตามด้วย "1 เลือก" แบบ synchronous
            // ในช่วงสั้น ๆ ถ้าปิด SidePanel ทันทีตอนเห็น "0 เลือก" (เหมือนโค้ดเดิมที่เขียนไว้ก่อนตรวจ)
            // sub-view ที่ครูกำลังเปิดดูอยู่จะถูกปิดไปเองกลางอากาศทุกรอบ auto-refresh โดยไม่มีใครแตะอะไร
            // เลย - ต้องรอให้ selection "นิ่ง" ก่อน (เข้าคิว Dispatcher ให้ ApplyClientsFilter ทำขั้น
            // reselect ให้เสร็จก่อน ซึ่งเป็น synchronous call เดียวกัน จึงจบก่อนคิวนี้จะได้รันเสมอ) ถึงจะ
            // ตัดสินใจปิดจริง - การเลือก/ยกเลิกเลือกที่ครูทำเองด้วยมือไม่มี "1 แล้วกลับไป 0" ภายในเฟรม
            // เดียวกันแบบนี้ จึงไม่กระทบพฤติกรรมปกติ
            // UI-11: เลื่อนการตัดสินใจปิดเสมอ (รวมถึง inspector ธรรมดา) - ไม่งั้น "0 เลือก" ชั่วคราวตอน
            // refresh ปิดแผงแล้ว "1 เลือก" เปิดใหม่พร้อม animation ทุกรอบ
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(ReconcileSidePanelAfterSelectionSettled));
            return;
        }

        var client = selected[0];

        // UI-3c (2026-11-03): sub-view ตัวหนึ่งเปิดอยู่ใน SidePanel - สลับเครื่องโดยไม่ปิดแผง (เปิดซ้ำ
        // ด้วยเครื่องใหม่) แทนการกลับไปโชว์ ClientInspector เฉยๆ (ดู ShowInSidePanel)
        if (_activeSidePanelReopen is { } reopen)
        {
            // UI-11: เครื่องเดิม (ClientGuid เดียวกัน) = ไม่ rebuild sub-view (ไม่งั้นข้อความที่พิมพ์ค้างอยู่
            // /โฟกัสหายทุก poll) เปิดซ้ำเฉพาะเมื่อเครื่องเปลี่ยนจริง
            var sameMachine = _inspectedClient is { } shown
                && string.Equals(shown.ClientGuid, client.ClientGuid, StringComparison.OrdinalIgnoreCase);
            _inspectedClient = client;
            if (!sameMachine)
            {
                reopen(client);
            }

            return;
        }

        _inspectedClient = client;
        _inspectorMulti = false;
        InspectorSingleScroll.Visibility = Visibility.Visible;
        InspectorMultiScroll.Visibility = Visibility.Collapsed;

        InspectorMachineName.Text = client.MachineName;
        InspectorCollapsedText.Text = client.MachineName;

        InspectorStatusBadge.Content = client.IsOnline ? "ONLINE" : "OFFLINE";
        InspectorStatusBadge.Tag = client.IsOnline ? "Online" : "Offline";

        InspectorEnforcementBadge.Content = client.EnforcementBadgeText;
        InspectorEnforcementBadge.Tag = client.EnforcementBadgeTag;

        // P2-S1: Tailscale ไม่พร้อม (เส้นทางสำรองใช้ไม่ได้จริง) ต่อท้ายป้ายเดิม ไม่เพิ่ม element ใหม่ใน layout
        var tsNotReady = client.TailscaleStatus == "notready";
        InspectorConnectionBadge.Content = (client.UsingFallback ? "TAILSCALE" : "LAN") + (tsNotReady ? " · Tailscale ไม่พร้อม" : "");
        InspectorConnectionBadge.Tag = client.UsingFallback || tsNotReady ? "Warning" : "Online";

        // การ์ด "นักเรียนที่ใช้อยู่" (WP3-5, 2026-10-31) - โผล่เฉพาะตอนมีคน login อยู่ (ดู
        // ClientMachineDto.HasActiveStudent) · ปุ่ม "บังคับ logout นักเรียน" ย้ายไปอยู่กลุ่ม "ควบคุม" ของ ActionPanel
        // โหมดฝัง (ดู EnsureInspectorActionsPanel)
        if (client.HasActiveStudent)
        {
            InspectorStudentCard.Visibility = Visibility.Visible;
            InspectorStudentName.Text = client.CurrentStudentName;
            InspectorStudentDetail.Text = client.CurrentStudentCode;
        }
        else
        {
            InspectorStudentCard.Visibility = Visibility.Collapsed;
        }

        EnsureInspectorActionsPanel(client);

        InspectorIp.Text = string.IsNullOrWhiteSpace(client.LastKnownIp) ? "-" : client.LastKnownIp;
        InspectorLastSeenLabel.Text = "เห็นล่าสุด";
        OnionProcOparetor.UI.Services.ThaiTime.SetValue(InspectorLastSeen, client.LastSeenAt);
        InspectorGuid.Text = client.ClientGuid;
        InspectorPollInterval.Text = client.PollIntervalOverrideSeconds is { } seconds
            ? $"{seconds} วินาที (ตั้งเฉพาะเครื่องนี้)"
            : "ตามค่าเริ่มต้นของระบบ";

        ApplyInspectorCollapsedVisual();
        ClientInspector.Visibility = Visibility.Visible;
        ApplyClientsPageReserve();

        // UI-4 (2026-11-04): ClientInspector ย้ายไปแสดงผ่าน MainWindow.SidePanel แทนการสไลด์เข้า/fade
        // เองใน cell ของตาราง (ลบโค้ด animation เดิมที่ขยับ InspectorSlide/Opacity ของตัวเองไปด้วย -
        // SidePanelHost เล่น slide-in ให้เองอยู่แล้วตอน Show() ครั้งแรก และ "ไม่เล่นซ้ำ" ถ้าสลับเครื่อง
        // ขณะเปิดอยู่ - ดู SidePanelHost.Show) ผลคือได้แผงที่ยาวเต็มความสูงหน้าต่างเหมือนแผงอื่นๆ ทั้ง 5
        // ตัว (ClientSettings/RunningProcesses/PendingCommands/RuleOverrides/ActionPanel) แทนที่จะถูกตัด
        // อยู่แค่ในการ์ดเนื้อหาของแท็บ Clients แบบเดิม
        ShowClientInspectorInSidePanel();

        UpdateToastOffset();
    }

    /// <summary>
    /// P1-C: เนื้อหา "เลือกแล้ว N เครื่อง" ในแผงขวาตัวเดียว (ClientInspector) - อัปเดตในที่เดิมตามการเลือก ไม่ปิด/เปิดแผงใหม่
    /// (ไม่เล่น animation ซ้ำ ไม่ย้าย focus ตอน refresh) · ไม่มี scrim - ตารางยังคลิกเพิ่ม/ลดเครื่องได้ ·
    /// หัว/ปุ่มหุบ-ปิด/ความกว้างเหมือนแบบเครื่องเดียว · "ล้างที่เลือก" = UnselectAll แล้วแผงปิดเอง
    /// </summary>
    private void ShowInspectorMulti(List<ClientMachineDto> selected)
    {
        // "คำสั่ง (ทุกเครื่อง)" / "คำสั่งอื่นๆ" ของหลายเครื่องเปิดอยู่ - เป้าหมายไม่ผูกกับการเลือก ปล่อยไว้ ไม่แทนที่
        if (_sidePanelPinned || Window.GetWindow(this) is not MainWindow)
        {
            return;
        }

        _activeSidePanelReopen = null;
        _inspectedClient = null;
        _inspectorMulti = true;

        var header = $"เลือกแล้ว {selected.Count} เครื่อง";
        InspectorMachineName.Text = header;
        InspectorCollapsedText.Text = header;
        InspectorMultiCommandsLabel.Text = $"คำสั่ง (กับทั้ง {selected.Count} เครื่อง)";

        var key = string.Join("|", selected.Select(c => c.ClientGuid));
        if (key != _inspectorMultiKey)
        {
            _inspectorMultiKey = key;
            InspectorMultiChips.ItemsSource = selected.OrderBy(c => c.MachineName, StringComparer.OrdinalIgnoreCase).ToList();
        }

        var online = selected.Count(c => c.IsOnline);
        var offline = selected.Where(c => !c.IsOnline).Select(c => c.MachineName).ToList();
        InspectorMultiOnlineText.Text = offline.Count == 0
            ? $"ออนไลน์ {online} · ออฟไลน์ 0"
            : $"ออนไลน์ {online} · ออฟไลน์ {offline.Count} ({string.Join(", ", offline.Take(3))}{(offline.Count > 3 ? " …" : "")} จะได้คำสั่งตอนกลับมาออนไลน์)";

        EnsureInspectorMultiActionsPanel(selected);

        InspectorSingleScroll.Visibility = Visibility.Collapsed;
        InspectorMultiScroll.Visibility = Visibility.Visible;
        ApplyInspectorCollapsedVisual();
        ClientInspector.Visibility = Visibility.Visible;
        ApplyClientsPageReserve();
        ShowClientInspectorInSidePanel();

        // SidePanelHost ย้าย focus เข้าแผงตอนเปิด - ครูกำลังคลิก/ลาก/กด Shift+ลูกศรในตารางเพื่อเลือกเพิ่ม จึงคืน
        // focus ให้ตารางทันทีที่แผงโหลดเสร็จ (เฉพาะตอน focus อยู่ในแผงที่เพิ่งเปิดจริง)
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            if (_inspectorMulti && ClientInspector.IsKeyboardFocusWithin)
            {
                ClientsGrid.Focus();
            }
        }));

        UpdateToastOffset();
    }

    private List<ClientMachineDto> SelectedClientsSnapshot() => ClientsGrid.SelectedItems.Cast<ClientMachineDto>().ToList();

    private async void InspectorMultiLockButton_Click(object sender, RoutedEventArgs e)
    {
        var selected = SelectedClientsSnapshot();
        await LockMachinesAsync(selected, $"{selected.Count} เครื่องที่เลือก");
    }

    private async void InspectorMultiUnlockButton_Click(object sender, RoutedEventArgs e)
    {
        var selected = SelectedClientsSnapshot();
        await UnlockMachinesAsync(selected, $"{selected.Count} เครื่องที่เลือก");
    }

    // 3 ปุ่มนี้ใช้ dialog เดิม (อ่านเครื่องที่เลือกไว้จากตารางเอง - ตรงกับความหมาย "กับทั้ง N เครื่อง")
    private void InspectorMultiMessageButton_Click(object sender, RoutedEventArgs e) => BroadcastMessageButton_Click(sender, e);

    private void InspectorMultiOpenUrlButton_Click(object sender, RoutedEventArgs e) => OpenUrlProgramButton_Click(sender, e);

    private void InspectorMultiFilesButton_Click(object sender, RoutedEventArgs e) => FilesButton_Click(sender, e);

    private void InspectorMultiClearButton_Click(object sender, RoutedEventArgs e) => ClientsGrid.UnselectAll();

    /// <summary>P2-C2: ปุ่มกุญแจในแถบหุบ - เครื่องเดียวหรือหลายเครื่องที่เลือกอยู่ (ถามยืนยัน + ข้อความทับหน้าจอเหมือนปุ่ม "ล็อกจอ" ในแผง)</summary>
    private async void InspectorStripLockButton_Click(object sender, RoutedEventArgs e)
    {
        var selected = SelectedClientsSnapshot();
        await LockMachinesAsync(selected, selected.Count == 1 ? selected[0].MachineName : $"{selected.Count} เครื่องที่เลือก");
    }

    /// <summary>P2-C2: ปุ่ม logout ในแถบหุบ (โผล่เฉพาะเครื่องเดียวที่มีนักเรียน login)</summary>
    private async void InspectorStripLogoutButton_Click(object sender, RoutedEventArgs e)
    {
        if (_inspectedClient is { } client)
        {
            await ForceLogoutStudentAsync(client);
        }
    }

    private ActionPanelWindow? _inspectorMultiActionPanel;

    /// <summary>
    /// P2-L1: "คำสั่งอื่นๆ" ของหลายเครื่อง (ActionPanel โหมดหลายเครื่อง) ฝังในแผงข้างตัวเดียว ไม่เปิดแผงที่สอง ·
    /// สร้างครั้งเดียวแล้วอัปเดตรายชื่อเครื่องที่เลือกในที่เดิมทุกครั้งที่การเลือกเปลี่ยน (ไม่เสียค่าที่พิมพ์ค้างในช่องหน่วงเวลา)
    /// </summary>
    private void EnsureInspectorMultiActionsPanel(List<ClientMachineDto> selected)
    {
        if (_inspectorMultiActionPanel is null)
        {
            var panel = new ActionPanelWindow(_apiClient, selected, _allClients, defaultToAll: false);
            panel.ShowEmbedded();
            panel.Closed += () => OnActionPanelClosed(panel, keepSidePanelOpen: true);
            _inspectorMultiActionPanel = panel;
            InspectorMultiActionsHost.Content = panel;
        }

        _inspectorMultiActionPanel.UpdateSelection(selected, _allClients);
    }

    /// <summary>คลิกตรงไหนในแถบหุบก็กางกลับได้ (ปุ่มด้านในจัดการคลิกของตัวเองและไม่ส่งต่อมาที่นี่)</summary>
    private void InspectorCollapsedStrip_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        SetInspectorCollapsed(false);
        e.Handled = true;
    }

    /// <summary>
    /// P1-C: ปิดแผงขวาและเลิกเลือกเครื่อง - ใช้ตอนออกจากระบบ/เซสชันหมดอายุ (แผงอยู่ใน MainWindow ไม่ได้อยู่ใน Dashboard
    /// จึงต้องสั่งปิดเอง) · เลิกเลือกก่อนปิด ไม่งั้น SidePanel.Closed จะเปิดแผงกลับมาเองเพราะยังมีเครื่องถูกเลือกอยู่
    /// </summary>
    public void CloseSidePanelForSessionEnd()
    {
        _activeSidePanelReopen = null;
        _sidePanelPinned = false;
        _inspectorMulti = false;
        _inspectedClient = null;
        _reloadingSelection = false;
        ClientsGrid.UnselectAll();
        ClientInspector.Visibility = Visibility.Collapsed;
        ApplyClientsPageReserve();
        if (Window.GetWindow(this) is MainWindow mw && mw.SidePanel.IsOpen)
        {
            mw.SidePanel.Close();
        }

        UpdateToastOffset();
    }

    /// <summary>
    /// UI-4 (2026-11-04): เปิด ClientInspector ผ่าน MainWindow.SidePanel (เต็มความสูงหน้าต่าง) - ไม่ใช้
    /// ShowInSidePanel ตัวกลาง (ซึ่งตั้ง <see cref="_activeSidePanelReopen"/> ด้วย) เพราะ field นั้นมี
    /// ไว้แทนความหมาย "sub-view ตัวหนึ่งจาก 5 ตัวเปิดอยู่แทน ClientInspector" โดยเฉพาะ - ถ้าตั้งให้
    /// ClientInspector ด้วย โค้ดข้างบน (if (_activeSidePanelReopen is { } reopen)) จะเข้าใจผิดว่ามี
    /// sub-view เปิดอยู่ทุกครั้งที่สลับเครื่องตอนแผงนี้แสดงอยู่
    /// </summary>
    private void ShowClientInspectorInSidePanel()
    {
        if (Window.GetWindow(this) is not MainWindow mainWindow)
        {
            return;
        }

        mainWindow.SidePanel.PanelWidth = ClientInspector.Width;
        mainWindow.SidePanel.Show(ClientInspector);
    }

    private void ApplyInspectorCollapsedVisual()
    {
        ClientInspector.Width = _inspectorCollapsed ? InspectorCollapsedWidth : InspectorExpandedWidth;
        InspectorExpanded.Visibility = _inspectorCollapsed ? Visibility.Collapsed : Visibility.Visible;
        InspectorCollapsedStrip.Visibility = _inspectorCollapsed ? Visibility.Visible : Visibility.Collapsed;

        // P2-C2: ปุ่มคำสั่งในแถบหุบ - ดูหน้าจอ/logout ใช้ได้เฉพาะเครื่องเดียว (logout เฉพาะตอนมีนักเรียน login) ·
        // ล็อก/ส่งข้อความใช้ได้ทั้งเครื่องเดียวและหลายเครื่อง
        var single = !_inspectorMulti;
        InspectorStripViewButton.Visibility = single ? Visibility.Visible : Visibility.Collapsed;
        InspectorStripLogoutButton.Visibility = single && _inspectedClient is { HasActiveStudent: true }
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    /// <summary>
    /// P2-C2 (wireframe p2-clients-states): ขอบขวาของหน้า Clients เว้น 48 (= ความกว้างแถบหุบ) ตอนมีแผงข้าง
    /// (เลือกเครื่อง) ทั้งสถานะหุบและกาง - ตารางจึงกว้างเท่ากันสองสถานะ แผงที่กางลอยทับตารางโดยไม่ดันตาราง ·
    /// ไม่เลือกเครื่องไหนเลย = เว้น 0 ตารางเต็มกว้าง
    /// </summary>
    private void ApplyClientsPageReserve()
    {
        var reserve = ClientInspector.Visibility == Visibility.Visible ? InspectorCollapsedWidth : 0d;
        if (Math.Abs(ClientsPageRoot.Margin.Right - reserve) > 0.5)
        {
            ClientsPageRoot.Margin = new Thickness(0, 12, reserve, 0);
        }
    }

    private ActionPanelWindow? _inspectorActionPanel;
    private string? _inspectorActionPanelGuid;

    /// <summary>
    /// P2-C2: แผงคำสั่งของเครื่องเดียว (ดู/ควบคุม/ตั้งค่า/อันตราย) ฝังอยู่ในแผงข้างตัวเดียวนี้ · สร้างใหม่เฉพาะเมื่อ
    /// เปลี่ยนเครื่อง (รอบ refresh ของเครื่องเดิมแค่อัปเดตข้อความปุ่ม ไม่เสียค่าที่พิมพ์ค้าง/โฟกัส)
    /// </summary>
    private void EnsureInspectorActionsPanel(ClientMachineDto client)
    {
        if (_inspectorActionPanel is not null
            && string.Equals(_inspectorActionPanelGuid, client.ClientGuid, StringComparison.OrdinalIgnoreCase))
        {
            _inspectorActionPanel.UpdateClient(client);
            return;
        }

        var panel = new ActionPanelWindow(_apiClient, client);
        panel.ShowEmbedded();
        panel.Closed += () => OnActionPanelClosed(panel, keepSidePanelOpen: true);
        panel.ForceLogoutRequested += c => _ = ForceLogoutStudentAsync(c);
        _inspectorActionPanel = panel;
        _inspectorActionPanelGuid = client.ClientGuid;
        InspectorActionsHost.Content = panel;
    }

    private void SetInspectorCollapsed(bool collapsed)
    {
        _inspectorCollapsed = collapsed;
        ApplyInspectorCollapsedVisual();

        // UI-4 (2026-11-04): ความกว้างของ content ต้องตรงกับ PanelWidth ของ SidePanelHost เป๊ะ (ดู
        // UI3C-FIX comment เดิมใน ShowInSidePanel) - sync ให้ตรงกันทุกครั้งที่หุบ/กาง เฉพาะตอนที่แผงกำลัง
        // แสดง ClientInspector อยู่จริง (ไม่ใช่ sub-view อื่น ซึ่งไม่มีปุ่มหุบ/กางนี้อยู่แล้วในทางปฏิบัติ)
        if (_activeSidePanelReopen is null
            && Window.GetWindow(this) is MainWindow mainWindow
            && mainWindow.SidePanel.IsOpen)
        {
            mainWindow.SidePanel.PanelWidth = ClientInspector.Width;
        }

        UpdateToastOffset();
    }

    private void InspectorCollapseButton_Click(object sender, RoutedEventArgs e) => SetInspectorCollapsed(true);

    private void InspectorExpandButton_Click(object sender, RoutedEventArgs e) => SetInspectorCollapsed(false);

    /// <summary>
    /// ปิดแผง = เลิกเลือกเครื่อง ไม่ใช่แค่ซ่อนแผง - ถ้าซ่อนเฉย ๆ แถวยังถูกเลือกค้าง คลิกแถวเดิมซ้ำจะไม่มี
    /// SelectionChanged ให้แผงกลับมา (ต้องคลิกเครื่องอื่นก่อนแล้วค่อยคลิกกลับ ซึ่งไม่มีใครเดาออก)
    /// </summary>
    private void CloseClientInspector() => ClientsGrid.UnselectAll();

    private void InspectorCloseButton_Click(object sender, RoutedEventArgs e) => CloseClientInspector();

    /// <summary>
    /// Esc ปิดแผงข้อมูลเครื่อง - ฟังด้วย handledEventsToo (ดู constructor) จึงต้องกันเองในกรณีที่ Esc
    /// มีเจ้าของอยู่แล้ว: ระหว่างควบคุมเครื่องแบบเต็มจอ (Esc ต้องไปถึงเครื่องนักเรียน) และตอนที่ focus
    /// อยู่ในช่องพิมพ์หรือ dropdown (Esc ของมันคือยกเลิก/ปิด dropdown ไม่ใช่ปิดแผง)
    /// </summary>
    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape
            || _liveViewFullscreenClientGuid is not null
            || ClientInspector.Visibility != Visibility.Visible
            || !ReferenceEquals(MainTabControl.SelectedItem, ClientsTabItem))
        {
            return;
        }

        if (Keyboard.FocusedElement is TextBox or PasswordBox or ComboBox or ComboBoxItem)
        {
            return;
        }

        CloseClientInspector();
        e.Handled = true;
    }

    /// <summary>
    /// P2-C3: toast ทับแผงข้างได้ ไม่ขยับหลบอีกต่อไป (ตัดสินใจ 13 พ.ย.) - คงเมธอดไว้เป็น no-op เพราะมี call site
    /// กระจายอยู่ในโค้ด Clients/Live View ที่ WP อื่นกำลังแก้ จะได้ไม่ชนกัน
    /// </summary>
    private void UpdateToastOffset()
    {
    }

    private async void InspectorViewScreenButton_Click(object sender, RoutedEventArgs e)
    {
        if (_inspectedClient is { } client)
        {
            await OpenLiveViewFullscreenAsync(client);
        }
    }

    // P2-C2: ปุ่ม "ดูโปรแกรม/ดูคำสั่งที่ค้าง/ตั้งค่า/ยกเว้นกฎ/คำสั่งอื่นๆ" ของ inspector เดิมย้ายเข้า ActionPanelWindow
    // โหมดฝัง (แผงเดียว) แล้ว - เหลือ helper เปิด dialog/แผงด้านล่างที่ยังถูกเรียกจาก OnActionPanelClosed และโหมดตรวจ UI

    private void OpenRunningProcessesDialog(ClientMachineDto client)
    {
        if (Window.GetWindow(this) is not MainWindow mainWindow)
        {
            return;
        }

        // UI-11: list ยาว -> dialog ใหญ่ (DialogHost) ไม่ใช่แผงข้าง
        var content = new RunningProcessesWindow(_apiClient, _labHubClient, client);
        content.CloseRequested += () => mainWindow.DialogHost.CloseTop(null);
        mainWindow.DialogHost.Push(content, _ => { });
    }

    private void OpenPendingCommandsDialog(ClientMachineDto client)
    {
        if (Window.GetWindow(this) is not MainWindow mainWindow)
        {
            return;
        }

        // UI-11: list ยาว -> dialog ใหญ่ (DialogHost) ไม่ใช่แผงข้าง
        var content = new PendingCommandsWindow(_apiClient, client);
        content.CloseRequested += () => mainWindow.DialogHost.CloseTop(null);
        mainWindow.DialogHost.Push(content, _ => { });
    }

    private void OpenClientSettingsInSidePanel(ClientMachineDto client)
    {
        var content = new ClientSettingsWindow(_apiClient, client);
        content.ResultChosen += async saved =>
        {
            (Window.GetWindow(this) as MainWindow)?.SidePanel.Close();
            if (saved)
            {
                await LoadAllDataAsync();
            }
        };
        ShowInSidePanel(content, OpenClientSettingsInSidePanel, panelWidth: 320);
    }

    /// <summary>
    /// บังคับ logout นักเรียนที่ใช้เครื่องนี้อยู่ (WP3-5, 2026-10-31) - GET /api/clients ไม่มี sessionId
    /// ติดมาด้วย (มีแค่ CurrentStudentId/Code/Name) จึงต้องถาม GET /api/students/sessions/active/{clientGuid}
    /// ใหม่ตอนกดปุ่มเพื่อเอา sessionId มาสั่ง force-logout ต่อ (ดู ApiClient.ForceLogoutStudentSessionAsync)
    /// </summary>
    private async System.Threading.Tasks.Task ForceLogoutStudentAsync(ClientMachineDto client)
    {
        if (!client.HasActiveStudent)
        {
            return;
        }

        var confirmed = ConfirmWindow.Show(
            $"บังคับ logout นักเรียน \"{client.CurrentStudentName}\" ({client.CurrentStudentCode}) จากเครื่อง \"{client.MachineName}\"?",
            "ยืนยันบังคับ logout", Window.GetWindow(this));
        if (!confirmed)
        {
            return;
        }

        var active = await _apiClient.GetActiveStudentSessionAsync(client.ClientGuid);
        if (active is not { Active: true, SessionId: { } sessionId })
        {
            ToastService.Error("ไม่พบ session ที่เปิดอยู่ของเครื่องนี้ (อาจออกจากระบบไปแล้ว)");
            await LoadAllDataAsync();
            return;
        }

        var (success, message) = await _apiClient.ForceLogoutStudentSessionAsync(sessionId);
        ShowResultToast(success, message);
        await LoadAllDataAsync();
    }

    private void OpenRuleOverridesDialog(ClientMachineDto client)
    {
        if (Window.GetWindow(this) is not MainWindow mainWindow)
        {
            return;
        }

        var content = new RuleOverridesWindow(_apiClient, client);
        content.CloseRequested += () => mainWindow.DialogHost.CloseTop(null);
        mainWindow.DialogHost.Push(content, async _ => await LoadAllDataAsync());
    }

    private void OpenActionPanelInSidePanel(ClientMachineDto client)
    {
        var panel = new ActionPanelWindow(_apiClient, client);
        panel.Closed += () => OnActionPanelClosed(panel);
        ShowInSidePanel(panel, OpenActionPanelInSidePanel, panelWidth: 380);
    }

    // ==================== ล็อก/ปลดล็อก (P1-C, 2026-11-11) ====================
    // แล็บมีห้องเดียว: "ทั้งห้อง" = ทุกเครื่อง · ใช้ร่วมกันทั้งปุ่มหน้าแรก (ทุกเครื่อง) และแผงขวาตอนเลือกหลายเครื่อง

    private const string MachinesLockedKey = "machines-locked";

    /// <summary>ล็อกจอ (ถามยืนยันพร้อมจำนวนเครื่อง แล้วถามข้อความทับหน้าจอ - ยกเลิกขั้นไหนก็ไม่ส่งอะไร)</summary>
    private async System.Threading.Tasks.Task LockMachinesAsync(List<ClientMachineDto> targets, string scopeLabel)
    {
        if (targets.Count == 0)
        {
            ToastService.Error("ไม่มีเครื่องให้ล็อก");
            return;
        }

        var mainWindow = (MainWindow)Window.GetWindow(this)!;
        var online = targets.Count(c => c.IsOnline);
        if (!ConfirmWindow.Show($"ล็อกจอ {targets.Count} เครื่อง ({scopeLabel}) · ออนไลน์ {online} เครื่อง?",
                "ยืนยันล็อกจอ", mainWindow, "ล็อกจอ"))
        {
            return;
        }

        var dialog = new LockScreenMessageWindow();
        dialog.ResultChosen += r => mainWindow.DialogHost.CloseTop(r);
        if (!await mainWindow.DialogHost.ShowAsync<bool>(dialog))
        {
            return;
        }

        var successCount = 0;
        foreach (var client in targets)
        {
            if (await _apiClient.SendCommandAsync(client.ClientGuid, "LockWorkstation", new { message = dialog.Message }))
            {
                successCount++;
            }
        }

        if (successCount == targets.Count)
        {
            ToastService.Success($"ล็อกจอแล้ว {successCount} เครื่อง ({scopeLabel})");
        }
        else
        {
            ToastService.Error($"ล็อกจอสำเร็จ {successCount}/{targets.Count} เครื่อง ({scopeLabel}) - เครื่องที่เหลืออาจออฟไลน์");
        }

        await RefreshLockStateAsync();
    }

    /// <summary>ปลดล็อกจอ (ถามยืนยันพร้อมจำนวนเครื่อง)</summary>
    private async System.Threading.Tasks.Task UnlockMachinesAsync(List<ClientMachineDto> targets, string scopeLabel)
    {
        if (targets.Count == 0)
        {
            ToastService.Error("ไม่มีเครื่องให้ปลดล็อก");
            return;
        }

        var mainWindow = (MainWindow)Window.GetWindow(this)!;
        if (!ConfirmWindow.Show($"ปลดล็อกจอ {targets.Count} เครื่อง ({scopeLabel})?", "ยืนยันปลดล็อกจอ", mainWindow, "ปลดล็อก"))
        {
            return;
        }

        var successCount = 0;
        foreach (var client in targets)
        {
            if (await _apiClient.SendCommandAsync(client.ClientGuid, "UnlockWorkstation", null))
            {
                successCount++;
            }
        }

        if (successCount == targets.Count)
        {
            ToastService.Success($"ปลดล็อกจอแล้ว {successCount} เครื่อง ({scopeLabel})");
        }
        else
        {
            ToastService.Error($"ปลดล็อกสำเร็จ {successCount}/{targets.Count} เครื่อง ({scopeLabel}) - เครื่องที่เหลืออาจออฟไลน์");
        }

        await RefreshLockStateAsync();
    }

    private System.Threading.Tasks.Task LockAllAsync() => LockMachinesAsync(_allClients.ToList(), "ทั้งห้อง");

    private System.Threading.Tasks.Task UnlockAllAsync() => UnlockMachinesAsync(_allClients.ToList(), "ทั้งห้อง");

    /// <summary>
    /// ถาม Server ว่าเครื่องไหนล็อกอยู่ (อนุมานจากคำสั่งล่าสุด) แล้วอัปเดตแถบบนหน้าแรก + ประกาศบนแถบหัว
    /// นับเฉพาะเครื่องที่ออนไลน์อยู่ (เครื่องออฟไลน์อาจรีบูตไปแล้ว) · ถามไม่ได้ = คงค่าเดิม
    /// </summary>
    private async System.Threading.Tasks.Task RefreshLockStateAsync()
    {
        var lockedGuids = await _apiClient.GetLockedClientGuidsAsync();
        if (lockedGuids is null)
        {
            return;
        }

        var lockedCount = _allClients.Count(c => c.IsOnline && lockedGuids.Contains(c.ClientGuid));
        ApplyLockedState(lockedCount);
    }

    private void ApplyLockedState(int lockedCount)
    {
        HomePage.SetLockedCount(lockedCount);

        if (lockedCount == 0)
        {
            _announcements.Clear(MachinesLockedKey);
            return;
        }

        _announcements.Set(new Announcement
        {
            Key = MachinesLockedKey,
            Severity = AnnouncementSeverity.Info,
            Title = $"ล็อกจออยู่ {lockedCount} เครื่อง",
            Detail = "สถานะอนุมานจากคำสั่งล็อก/ปลดล็อกล่าสุดที่เครื่องรับสำเร็จ",
            FixText = "ปลดล็อกทุกเครื่อง",
            Fix = async () => await UnlockAllAsync()
        });
    }

    private async void BroadcastMessageButton_Click(object sender, RoutedEventArgs e)
    {
        var selected = ClientsGrid.SelectedItems.Cast<ClientMachineDto>().ToList();

        // UI-3b (2026-11-03): ฝังใน DialogHost ของ MainWindow
        var mainWindow = (MainWindow)Window.GetWindow(this)!;
        var dialog = new BroadcastMessageWindow(selected.Count);
        dialog.ResultChosen += r => mainWindow.DialogHost.CloseTop(r);
        var result = await mainWindow.DialogHost.ShowAsync<bool>(dialog);

        if (!result)
        {
            return;
        }

        var targets = dialog.SendToAll ? _allClients : selected;

        if (targets.Count == 0)
        {
            ToastService.Error("ไม่มีเครื่องให้ส่งข้อความ");
            return;
        }

        var successCount = 0;
        foreach (var client in targets)
        {
            var payload = new
            {
                message = dialog.MessageText,
                title = string.IsNullOrEmpty(dialog.MessageTitle) ? null : dialog.MessageTitle
            };

            var success = await _apiClient.SendCommandAsync(client.ClientGuid, "BroadcastMessage", payload);
            if (success) successCount++;
        }

        if (successCount == targets.Count)
        {
            ToastService.Success($"ส่งข้อความขึ้นจอแล้ว {successCount} เครื่อง");
        }
        else
        {
            // ส่งไม่ครบต้องค้างให้เห็น (error ไม่หายเอง) ไม่งั้นครูจะเข้าใจว่านักเรียนทุกคนเห็นข้อความแล้ว
            ToastService.Error($"ส่งข้อความสำเร็จ {successCount}/{targets.Count} เครื่อง - เครื่องที่เหลืออาจออฟไลน์");
        }
    }

    /// <summary>
    /// ปุ่ม ACTIONS (ทุกเครื่อง) บนแถบคำสั่งระดับห้อง - แผงเดียวกับปุ่มในแถบเลือก ต่างกันแค่ตั้งเป้า
    /// เริ่มต้นเป็น "ทุกเครื่อง" และ **เปิดได้โดยไม่ต้องเลือกเครื่องก่อน**
    ///
    /// เดิมทางเข้าเดียวคือปุ่มในแถบเลือก ซึ่งโผล่เมื่อมี selection เท่านั้น และตัว handler ก็ปฏิเสธถ้า
    /// เลือก 0 เครื่อง - แปลว่าจะสั่งทั้งห้องต้องไปเลือกเครื่องที่ไม่ได้ตั้งใจจะสั่งก่อนหนึ่งเครื่อง
    /// แล้วค่อยสลับเป็น "ทุกเครื่อง" ในแผง
    /// </summary>
    private void RoomActionsButton_Click(object sender, RoutedEventArgs e)
    {
        var selected = ClientsGrid.SelectedItems.Cast<ClientMachineDto>().ToList();
        var panel = new ActionPanelWindow(_apiClient, selected, _allClients, defaultToAll: true);
        panel.Closed += () => OnActionPanelClosed(panel);
        ShowInSidePanel(panel, _ => { }, panelWidth: 380, pinned: true);
    }

    /// <summary>
    /// ปุ่ม "เปิด URL/โปรแกรม" บนแถบคำสั่งของ Clients (WP4-1, 2026-11-01) - ส่งเครื่องที่เลือกไว้ + ห้องที่
    /// กรองอยู่ตอนนี้ (ถ้ามี) ให้ OpenUrlWindow เป็นค่าเริ่มต้น เหมือนปุ่มอื่นบนแถบนี้
    ///
    /// OpenUrlWindow เป็น dialog แบบเดียวกับ ActionPanelWindow (ฝาก PendingReport ไว้แล้วปิดตัวเองก่อน)
    /// จึงเปิด ActionReportWindow ต่อที่นี่เอง (ไม่เรียก RunActionPanelAsync เพราะ method นั้นรับเฉพาะ
    /// ActionPanelWindow - คัดลอกบล็อกเปิดหน้า report มาเฉพาะส่วนที่ต้องใช้ ไม่แก้ RunActionPanelAsync
    /// เดิมเพื่อลดความเสี่ยงชนกับ WP4-2 ที่แก้ไฟล์นี้พร้อมกัน)
    /// </summary>
    private async void OpenUrlProgramButton_Click(object sender, RoutedEventArgs e)
    {
        var selected = ClientsGrid.SelectedItems.Cast<ClientMachineDto>().ToList();

        // UI-3b (2026-11-03): ฝังใน DialogHost ของ MainWindow
        var mainWindow = (MainWindow)Window.GetWindow(this)!;
        var dialog = new OpenUrlWindow(_apiClient, selected, _allClients);
        dialog.ResultChosen += r => mainWindow.DialogHost.CloseTop(r);
        await mainWindow.DialogHost.ShowAsync<bool>(dialog);

        if (dialog.PendingReport is not { } request)
        {
            return;
        }

        // UI-3c (2026-11-03): ActionReportWindow ย้ายไป DialogHost (dialog ใหญ่) แล้ว - ลอยทับหน้าหลัก
        // ได้ตลอด (modal) จึงไม่มี "ซ่อนอยู่หลัง Dashboard" ให้ toast พาไปหาอีกต่อไป (ดู OnActionPanelClosed)
        // Push ตรงๆ (ไม่ผ่าน ShowAsync) เพราะต้องการให้ dialog นี้ลอยอยู่ต่อแบบ non-blocking (ครู
        // ปิด toast/ทำงานอื่นต่อได้ทันทีโดยไม่ต้อง await การปิด report)
        var report = new ActionReportWindow(_apiClient, _labHubClient, request);
        report.CloseRequested += () => mainWindow.DialogHost.CloseTop(null);
        mainWindow.DialogHost.Push(report, _ => { });

        ToastService.Info($"ส่งคำสั่ง \"{request.ActionLabel}\" ไป {request.Rows.Count} เครื่อง");
    }

    /// <summary>
    /// ปุ่ม "แจก/เก็บไฟล์" บนแถบคำสั่งของ Clients (WP4-3, 2026-11-01) - ส่งเครื่องที่เลือกไว้ + ห้องที่
    /// กรองอยู่ตอนนี้ (ถ้ามี) ให้ FilesWindow เป็นค่าเริ่มต้น เหมือน OpenUrlProgramButton_Click ข้างบน
    ///
    /// ต่างจาก OpenUrlWindow ตรงที่ FilesWindow ไม่ปิดตัวเองแล้วฝาก PendingReport - เปิดด้วย Show()
    /// (non-modal) ค้างไว้เอง เพราะต้องโชว่สถานะงานเก็บไฟล์ต่อเนื่อง (ดู doc comment บน FilesWindow)
    /// </summary>
    private void FilesButton_Click(object sender, RoutedEventArgs e)
    {
        var selected = ClientsGrid.SelectedItems.Cast<ClientMachineDto>().ToList();

        if (Window.GetWindow(this) is not MainWindow mainWindow)
        {
            return;
        }

        // UI-3c (2026-11-03): ย้ายไป DialogHost ขนาดใหญ่ (เดิมเป็น Window ลอยไม่ modal ค้างไว้โชว่สถานะ
        // งานเก็บไฟล์ต่อเนื่อง - ตอนนี้ยังปิดได้ตลอดเวลาเหมือนเดิม แค่บัง Dashboard ไว้ระหว่างเปิด)
        var content = new FilesWindow(_apiClient, _labHubClient, selected, _allClients);
        content.CloseRequested += () => mainWindow.DialogHost.CloseTop(null);
        mainWindow.DialogHost.Push(content, _ => { });
    }

    /// <summary>
    /// ปุ่ม "ส่งจอครู" บนแถบคำสั่งของ Clients (WP4-4, 2026-11-01) - ส่งเครื่องที่เลือกไว้ + ห้องที่กรอง
    /// อยู่ตอนนี้ (ถ้ามี) ให้ ScreenBroadcastSetupWindow เป็นค่าเริ่มต้น เหมือน OpenUrlProgramButton_Click
    /// ข้างบน แต่ต่างกันที่ ScreenBroadcastSetupWindow เรียก API ส่ง command เองจบในตัว (เหมือน
    /// dialog อื่น) แล้วคืน StartedSession กลับมา - ที่นี่แค่เปิด BroadcastWarningBarWindow ต่อ
    /// (เป็นเจ้าของ ScreenCaptureService ตัวจริง - ดู doc comment บนคลาสนั้น)
    /// </summary>
    private async void ScreenBroadcastButton_Click(object sender, RoutedEventArgs e)
    {
        var selected = ClientsGrid.SelectedItems.Cast<ClientMachineDto>().ToList();

        // UI-3b (2026-11-03): ฝังใน DialogHost ของ MainWindow
        var mainWindow = (MainWindow)Window.GetWindow(this)!;
        var dialog = new ScreenBroadcastSetupWindow(_apiClient, selected, _allClients);
        dialog.ResultChosen += r => mainWindow.DialogHost.CloseTop(r);
        var started = await mainWindow.DialogHost.ShowAsync<bool>(dialog);
        if (!started || dialog.StartedSession is not { } session)
        {
            return;
        }

        var warningBar = new BroadcastWarningBarWindow(_apiClient, _labHubClient, session);
        warningBar.Show();

        ToastService.Info(session.FailCount > 0
            ? $"เริ่มส่งจอแล้ว {session.SuccessCount}/{session.Targets.Count} เครื่อง"
            : $"เริ่มส่งจอแล้ว {session.SuccessCount} เครื่อง");
    }

    private async void ResetUserPasswordButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: UserDto user })
        {
            if (user.IsBuiltIn)
            {
                ToastService.Info("ไม่แนะนำให้ reset password ของ built-in Administrator ด้วยวิธีนี้ ใช้ \"เปลี่ยนรหัสผ่านของฉัน\" ในหน้าตั้งค่าแทน");
                return;
            }

            // UI-3b (2026-11-03): ฝังใน DialogHost ของ MainWindow
            var mainWindow = (MainWindow)Window.GetWindow(this)!;
            var resetWindow = new ResetPasswordWindow(user.Username);
            resetWindow.ResultChosen += r => mainWindow.DialogHost.CloseTop(r);
            var result = await mainWindow.DialogHost.ShowAsync<bool>(resetWindow);

            if (result && !string.IsNullOrEmpty(resetWindow.NewPassword))
            {
                var (success, message) = await _apiClient.ResetUserPasswordAsync(user.Id, resetWindow.NewPassword);
                ShowResultToast(success, message);
                await LoadAllDataAsync();
            }
        }
    }

    private List<ClientMachineDto> _allClients = new();
    private List<RuleDto> _allRules = new();
    private List<LogEntryDto> _allLogs = new();
    private List<RoomDto> _allRooms = new();

    /// <summary>true ระหว่างกำลังเขียน RoomFilterCombo.Items ใหม่ (ทุกครั้งที่ LoadAllDataAsync ทำงาน) -
    /// กัน SelectionChanged ที่ยิงขึ้นมาตอนกำลังตั้ง ItemsSource/SelectedValue กลับไปกรองซ้ำ/เขียน settings
    /// ทับตัวเองเปล่าๆ (ดู RoomFilterCombo_SelectionChanged)</summary>

    // ==================== Audit Log tab ====================
    // ตั้งใจไม่ผูกกับ LoadAllDataAsync/_allLogs pattern (โหลดทั้งหมดทุก tick) เพราะ volume คาดว่าสูง
    // กว่ามาก - โหลดเฉพาะหน้าปัจจุบันตอนแท็บ active เท่านั้น (ดู MainTabControl_SelectionChanged
    // และ _autoRefreshTimer.Tick ใน constructor)
    private const int AuditLogPageSize = 100;
    private int _auditLogPage = 1;
    private int _auditLogTotalCount;
    private readonly DispatcherTimer _auditLogFilterDebounceTimer;

    /// <summary>
    /// true = sub-tab "Audit" ของ LogsTabItem กำลังแสดงอยู่ (WP3-5, 2026-10-31) - Logs/Audit เดิมเป็น
    /// 2 TabItem แยกบน MainTabControl รวมมาเป็นหน้าเดียว 2 sub-tab ตาม wireframe con-logs.dc.html
    /// ตัวนี้แทนที่การเทียบ MainTabControl.SelectedItem == AuditLogTabItem แบบเดิมทั้งหมด (Audit ไม่ใช่
    /// TabItem ของ MainTabControl อีกต่อไป - ดู SetLogsSubTab/SelectAuditLogSubTab)
    /// </summary>
    private bool _auditSubTabSelected;

    /// <summary>สลับ sub-tab Activity/Audit ของ LogsTabItem - สลับ Visibility ของเนื้อหา + สไตล์ปุ่ม (ปุ่มที่เลือกอยู่ = ButtonPrimary)</summary>
    private void SetLogsSubTab(bool isAudit)
    {
        _auditSubTabSelected = isAudit;
        ActivityLogSubTabContent.Visibility = isAudit ? Visibility.Collapsed : Visibility.Visible;
        AuditLogSubTabContent.Visibility = isAudit ? Visibility.Visible : Visibility.Collapsed;
        ActivityLogSubTabButton.Style = (Style)FindResource(isAudit ? "ButtonSecondary" : "ButtonPrimary");
        AuditLogSubTabButton.Style = (Style)FindResource(isAudit ? "ButtonPrimary" : "ButtonSecondary");
    }

    private async void LogsSubTabButton_Click(object sender, RoutedEventArgs e)
    {
        var isAudit = ReferenceEquals(sender, AuditLogSubTabButton);
        SetLogsSubTab(isAudit);

        if (isAudit)
        {
            await LoadActivityLogPageAsync();
        }
    }

    /// <summary>ใช้จากที่อื่นที่อยากเปิด Console ไปตรงหน้า Audit Log เลย (เช่น toast "เปิด Audit Log" ด้านบน)</summary>
    private async void SelectAuditLogSubTab()
    {
        MainTabControl.SelectedItem = LogsTabItem;
        SetLogsSubTab(isAudit: true);
        await LoadActivityLogPageAsync();
    }

    private void ApplyClientsFilter()
    {
        // จำ selection เดิมไว้ก่อนเปลี่ยน ItemsSource (ไม่งั้นจะหลุดทุกครั้งที่ reload ข้อมูล
        // เช่นตอน auto-refresh ทุก 10 วิ หรือตอนพิมพ์ค้นหา) แล้วเลือกคืนให้ตาม Id หลังโหลดเสร็จ
        var selectedIds = ClientsGrid.SelectedItems.Cast<ClientMachineDto>().Select(c => c.Id).ToHashSet();

        // เติม gate ทั้งห้องลงทุกแถวก่อนผูกเข้าตาราง - คอลัมน์ ENFORCEMENT แสดง "ผลจริง" ที่ Agent
        // ทำอยู่ ไม่ใช่แค่ค่ารายเครื่อง (ดู ClientMachineDto.EnforcementBadgeText) ถ้าอ่านค่า global
        // ไม่ได้เลย ให้ถือว่าเปิด = แสดงผลแบบเดิมทุกประการ ไม่ใช่ขึ้น OFF (GLOBAL) ผิดๆ ทั้งตาราง
        var globalEnforcementEnabled = _globalState?.IsEnabled ?? true;

        // ไฮไลต์แถวที่ยกมืออยู่ (WP4-2, 2026-11-01) - ดู ClientMachineDto.HasRaisedHand/ClientsGrid.RowStyle
        var raisedHandClientGuids = _raiseHandQueue.Select(e => e.ClientGuid).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var client in _allClients)
        {
            client.GlobalEnforcementEnabled = globalEnforcementEnabled;
            client.HasRaisedHand = raisedHandClientGuids.Contains(client.ClientGuid);
        }

        // ตัวเลขบนการ์ดคิดจาก _allClients เสมอ ไม่ใช่จากผลที่กรองแล้ว - ไม่งั้นพอกด "ออนไลน์" การ์ด
        // "ออฟไลน์" จะกลายเป็น 0 ทันที ซึ่งอ่านแล้วเหมือนเครื่องหายไปจากระบบจริง ๆ การ์ดต้องบอก
        // "ห้องนี้มีอะไรอยู่บ้าง" คงที่ ส่วนตารางข้างล่างต่างหากที่เป็นตัวตอบ "ตอนนี้กำลังดูอะไรอยู่"
        ClientStatAll.Tag = _allClients.Count.ToString();
        ClientStatOnline.Tag = _allClients.Count(c => c.IsOnline).ToString();
        ClientStatOffline.Tag = _allClients.Count(c => !c.IsOnline).ToString();
        ClientStatNotEnforcing.Tag = _allClients.Count(c => !c.EffectiveEnabled).ToString();

        var keyword = ClientsSearchBox.Text.Trim();
        var byStatus = _clientStatusFilter switch
        {
            ClientStatusFilter.Online => _allClients.Where(c => c.IsOnline),
            ClientStatusFilter.Offline => _allClients.Where(c => !c.IsOnline),
            ClientStatusFilter.NotEnforcing => _allClients.Where(c => !c.EffectiveEnabled),
            _ => _allClients
        };

        // P1-C: ไม่มีตัวกรองห้อง (แล็บมีห้องเดียว)
        var byRoom = byStatus;

        var filtered = (string.IsNullOrEmpty(keyword)
            ? byRoom
            : byRoom.Where(c => c.MachineName.Contains(keyword, StringComparison.OrdinalIgnoreCase))).ToList();

        // UI-13: ผูกใหม่ + เลือกแถวเดิมกลับ ยิง SelectionChanged ติดกันหลายครั้ง - ข้าม UpdateClientInspector
        // ระหว่างนั้น แล้วเรียกครั้งเดียวตอนท้ายเมธอด (ดู _reloadingSelection)
        _reloadingSelection = true;
        ClientsGrid.ItemsSource = filtered;

        // แยก "ยังไม่มีเครื่องเลย" ออกจาก "กรองแล้วไม่เจอ" - คนละสถานการณ์ และทางออกคนละอย่าง
        // (อันแรกคือไปติดตั้ง Agent อันหลังคือล้างตัวกรอง) ของเดิมขึ้นข้อความเดียวกันทั้งสองกรณี
        var filteringSomething = !string.IsNullOrEmpty(keyword) || _clientStatusFilter != ClientStatusFilter.All;
        if (filtered.Count > 0)
        {
            ClientsEmptyText.Visibility = Visibility.Collapsed;
        }
        else
        {
            ClientsEmptyText.Visibility = Visibility.Visible;
            if (filteringSomething)
            {
                ClientsEmptyText.Content = "ไม่มีเครื่องที่ตรงกับตัวกรอง";
                ClientsEmptyText.Tag = _allClients.Count > 0
                    ? $"ในระบบมีทั้งหมด {_allClients.Count} เครื่อง - ลองล้างคำค้นหรือกดการ์ด \"ทั้งหมด\""
                    : null;
            }
            else
            {
                ClientsEmptyText.Content = "ยังไม่มีเครื่องในระบบ";
                ClientsEmptyText.Tag = "เครื่องจะขึ้นมาเองเมื่อ Agent ติดตั้งแล้ว poll เข้ามาครั้งแรก";
            }
        }

        try
        {
            foreach (var client in filtered.Where(c => selectedIds.Contains(c.Id)))
            {
                ClientsGrid.SelectedItems.Add(client);
            }
        }
        finally
        {
            _reloadingSelection = false;
        }

        UpdateClientInspector();
    }

    /// <summary>ตัวกรองสถานะที่การ์ดตัวเลขด้านบนตาราง Clients เลือกอยู่</summary>
    private enum ClientStatusFilter
    {
        All,
        Online,
        Offline,
        NotEnforcing
    }

    private ClientStatusFilter _clientStatusFilter = ClientStatusFilter.All;

    private void LiveViewFilterButton_Click(object sender, RoutedEventArgs e)
    {
        _liveViewFilterHand = LiveViewFilterHandButton.IsChecked == true;
        _liveViewFilterOnline = LiveViewFilterOnlineButton.IsChecked == true;
        _liveViewFilterEvent = LiveViewFilterEventButton.IsChecked == true;
        SyncLiveViewGrid();
    }

    /// <summary>ปรับขนาด cell ทุกช่องที่เปิดอยู่ตอนนี้ตรงๆ (ไม่ต้อง sync ใหม่ทั้งกริด - ขนาดไม่กระทบว่าเครื่องไหนควรแสดง)</summary>
    private void LiveViewSizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => ApplyLiveViewCellSizes();

    private void LiveViewGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) ApplyLiveViewCellSizes();
    }

    /// <summary>
    /// P2-F2: ค่าบนสไลเดอร์ = ความกว้างขั้นต่ำที่ต้องการของ cell · จำนวนคอลัมน์ = เท่าที่ใส่ได้ในความกว้างจริง
    /// แล้วขยาย cell ให้เต็มแถวพอดี (เดิม cell กว้างคงที่ ทำให้จอ 1440 เหลือแถบดำว่างด้านขวา)
    /// </summary>
    private void ApplyLiveViewCellSizes()
    {
        if (_liveViewCells.Count == 0)
        {
            return;
        }

        const double cellMarginX = 12; // Margin ซ้าย+ขวาของ cell (6+6) ดู CreateLiveViewCell
        var desired = Math.Max(1, LiveViewSizeSlider.Value);
        var available = LiveViewGrid.ActualWidth;
        var width = desired;
        if (available > desired + cellMarginX)
        {
            var columns = Math.Max(1, (int)Math.Floor(available / (desired + cellMarginX)));
            width = Math.Floor(available / columns - cellMarginX);
        }

        var height = Math.Round(width * 0.68); // ~16:10 รวมพื้นที่ป้ายชื่อด้านล่าง
        foreach (var cell in _liveViewCells.Values)
        {
            cell.Border.Width = width;
            cell.Border.Height = height;
        }
    }

    /// <summary>ปุ่ม "คำสั่ง... (N)" บนแถบตัวกรอง - เปิดเฉพาะเครื่องที่ Ctrl+คลิกเลือกไว้ใน grid ผ่าน ActionPanelWindow เดิม (bulk mode เดียวกับปุ่ม ACTIONS ของแท็บ Clients)</summary>
    private void LiveViewBulkActionsButton_Click(object sender, RoutedEventArgs e)
    {
        var selected = _liveViewSelectedGuids
            .Select(guid => _allClients.FirstOrDefault(c => c.ClientGuid == guid))
            .Where(c => c is not null)
            .Cast<ClientMachineDto>()
            .ToList();

        if (selected.Count == 0)
        {
            return;
        }

        var panel = new ActionPanelWindow(_apiClient, selected, _allClients, defaultToAll: false);
        panel.Closed += () => OnActionPanelClosed(panel);
        ShowInSidePanel(panel, _ => { }, panelWidth: 380);
    }

    private void ClientStatFilter_Checked(object sender, RoutedEventArgs e)
    {
        // ยิงตั้งแต่ตอน InitializeComponent จาก IsChecked="True" ที่ตั้งไว้ใน XAML ซึ่งเป็นจังหวะที่
        // ClientsGrid/ClientsSearchBox ยังไม่พร้อม - เช็คก่อนเสมอ (pattern เดียวกับ AuditLog filter
        // ที่มี comment เรื่องนี้อยู่แล้ว)
        if (!IsLoaded)
        {
            _clientStatusFilter = ClientStatusFilter.All;
            return;
        }

        _clientStatusFilter =
            ReferenceEquals(sender, ClientStatOnline) ? ClientStatusFilter.Online :
            ReferenceEquals(sender, ClientStatOffline) ? ClientStatusFilter.Offline :
            ReferenceEquals(sender, ClientStatNotEnforcing) ? ClientStatusFilter.NotEnforcing :
            ClientStatusFilter.All;

        ApplyClientsFilter();
    }

    private void ApplyRulesFilter()
    {
        var keyword = RulesSearchBox.Text.Trim();
        var filtered = string.IsNullOrEmpty(keyword)
            ? _allRules
            : _allRules.Where(r =>
                r.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                r.PublisherName.Contains(keyword, StringComparison.OrdinalIgnoreCase)).ToList();
        RulesGrid.ItemsSource = filtered;
        RulesEmptyText.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyLogsFilter()
    {
        var keyword = LogsSearchBox.Text.Trim();
        var filtered = string.IsNullOrEmpty(keyword)
            ? _allLogs
            : _allLogs.Where(l =>
                l.MachineName.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                (l.ProcessPath?.Contains(keyword, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (l.DetectedPublisher?.Contains(keyword, StringComparison.OrdinalIgnoreCase) ?? false)).ToList();
        LogsGrid.ItemsSource = filtered;
        LogsEmptyText.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ClientsSearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyClientsFilter();
    private void RulesSearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyRulesFilter();
    private void LogsSearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyLogsFilter();

    /// <summary>
    /// โหลด audit log หน้าปัจจุบัน (_auditLogPage) ตาม filter ที่เลือกอยู่ตอนนี้ - เรียกตอนแท็บถูกเลือก,
    /// filter เปลี่ยน, กด Prev/Next, หรือ auto-refresh tick ขณะแท็บนี้ active เท่านั้น (ไม่โหลดทั้งตาราง
    /// ทีเดียวแบบแท็บอื่น เพราะ volume คาดว่าสูงกว่ามาก - ดู comment field ด้านบน)
    /// </summary>
    private async Task LoadActivityLogPageAsync()
    {
        // _apiClient ยังเป็น null ตอน InitializeComponent() กำลังรัน (constructor เรียก
        // InitializeComponent ก่อนแล้วค่อย assign _apiClient - ComboBox ที่ตั้ง SelectedIndex="0"
        // ใน XAML ยิง SelectionChanged ทันทีตอน parse ซึ่งเร็วกว่านั้น) ป้องกันไว้เผื่อถูกเรียกเร็วเกินไป
        if (_apiClient is null)
        {
            return;
        }

        try
        {
            var category = AuditLogCategoryFilter.SelectedIndex switch
            {
                1 => "AdminAction",
                2 => "AgentConnectivity",
                3 => "SystemEvent",
                _ => (string?)null
            };
            var minSeverity = AuditLogSeverityFilter.SelectedIndex switch
            {
                1 => "Info",
                2 => "Warning",
                3 => "Error",
                _ => (string?)null
            };
            var clientGuid = string.IsNullOrWhiteSpace(AuditLogClientGuidFilter.Text)
                ? null
                : AuditLogClientGuidFilter.Text.Trim();

            var pageResult = await _apiClient.GetActivityLogAsync(category, minSeverity, clientGuid, _auditLogPage, AuditLogPageSize);

            AuditLogGrid.ItemsSource = pageResult.Items;
            AuditLogEmptyText.Visibility = pageResult.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            _auditLogTotalCount = pageResult.TotalCount;
            var totalPages = Math.Max(1, (int)Math.Ceiling(pageResult.TotalCount / (double)AuditLogPageSize));
            AuditLogPageInfoText.Text = $"หน้า {pageResult.Page}/{totalPages} ({pageResult.TotalCount} รายการ)";
        }
        catch (Exception ex)
        {
            ToastService.Error($"โหลด Audit Log ไม่สำเร็จ: {ex.Message}");
        }
    }

    private async void AuditLogFilter_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_apiClient is null)
        {
            return; // ถูกยิงระหว่าง InitializeComponent จาก SelectedIndex="0" ที่ตั้งไว้ใน XAML
        }

        _auditLogPage = 1;
        await LoadActivityLogPageAsync();
    }

    /// <summary>debounce 400ms กันยิง request ทุกตัวอักษรที่พิมพ์ในช่อง client GUID filter</summary>
    private void AuditLogClientGuidFilter_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_apiClient is null)
        {
            return;
        }

        _auditLogFilterDebounceTimer.Stop();
        _auditLogFilterDebounceTimer.Start();
    }

    private async void AuditLogPrevButton_Click(object sender, RoutedEventArgs e)
    {
        if (_auditLogPage <= 1)
        {
            return;
        }

        _auditLogPage--;
        await LoadActivityLogPageAsync();
    }

    private async void AuditLogNextButton_Click(object sender, RoutedEventArgs e)
    {
        var totalPages = Math.Max(1, (int)Math.Ceiling(_auditLogTotalCount / (double)AuditLogPageSize));
        if (_auditLogPage >= totalPages)
        {
            return;
        }

        _auditLogPage++;
        await LoadActivityLogPageAsync();
    }

    // ==================== Attendance tab: ประวัติการใช้เครื่อง (WP3-5, 2026-10-31) ====================
    // ตรงตาม wireframe docs/wireframes/nf-attendance.dc.html - ใช้ดูประกอบเท่านั้น ไม่ใช่ใบเช็คชื่อทางการ
    // (ดู docs/roadmap.md "ไม่มีตาราง/คาบเรียน") โหลดเฉพาะตอนแท็บ active เหมือน Audit Log ข้างบน (pattern
    // เดียวกัน - volume อาจสูงถ้าโรงเรียนใช้งานมานาน)

    private List<StudentSessionHistoryRowDto> _attendanceRows = new();
    private readonly DispatcherTimer _attendanceFilterDebounceTimer;
    // กันวนซ้ำ: การเติม combo ใน LoadAttendanceAsync ยิง SelectionChanged → AttendanceFilter_Changed →
    // LoadAttendanceAsync อีกรอบไม่จบ (เจอเป็น stack overflow ในโหมดตรวจ UI 2026-10-31)
    private bool _attendanceSuppressFilterEvents;

    /// <summary>เติม AttendanceClassFilterCombo จากห้องเรียนที่ปรากฏจริงในผลลัพธ์ล่าสุด (ไม่มี endpoint
    /// แยกสำหรับ "รายชื่อห้องเรียนทั้งหมด" - Student.ClassName เป็น string ธรรมดา ไม่ใช่ตารางแยก)</summary>
    private void PopulateAttendanceClassFilterCombo()
    {
        var previousSelection = AttendanceClassFilterCombo.SelectedItem as string;
        var classNames = _attendanceRows
            .Select(r => r.Student?.ClassName)
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Distinct()
            .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var options = new List<string> { "ทุกห้องเรียน" };
        options.AddRange(classNames!);

        AttendanceClassFilterCombo.ItemsSource = options;
        AttendanceClassFilterCombo.SelectedItem = options.FirstOrDefault(o => o == previousSelection) ?? options[0];
    }

    private async Task LoadAttendanceAsync()
    {
        if (_apiClient is null)
        {
            return;
        }

        int? roomId = null; // P1-C: ไม่มีตัวกรองห้อง (แล็บมีห้องเดียว)
        var className = AttendanceClassFilterCombo.SelectedItem as string;
        if (className == "ทุกห้องเรียน")
        {
            className = null;
        }
        var search = string.IsNullOrWhiteSpace(AttendanceSearchBox.Text) ? null : AttendanceSearchBox.Text.Trim();

        _attendanceRows = await _apiClient.GetStudentSessionHistoryAsync(roomId: roomId, className: className, search: search);
        _attendanceSuppressFilterEvents = true;
        try { PopulateAttendanceClassFilterCombo(); }
        finally { _attendanceSuppressFilterEvents = false; }

        AttendanceGrid.ItemsSource = _attendanceRows;
        AttendanceEmptyText.Visibility = _attendanceRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void AttendanceFilter_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_apiClient is null)
        {
            return; // ยิงระหว่าง InitializeComponent
        }

        if (_attendanceSuppressFilterEvents)
        {
            return; // ยิงจากการเติม combo เอง ไม่ใช่ผู้ใช้เลือก
        }

        await LoadAttendanceAsync();
    }

    /// <summary>debounce 400ms กันยิง request ทุกตัวอักษรที่พิมพ์ (pattern เดียวกับ AuditLogClientGuidFilter_TextChanged)</summary>
    private void AttendanceSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_apiClient is null)
        {
            return;
        }

        _attendanceFilterDebounceTimer.Stop();
        _attendanceFilterDebounceTimer.Start();
    }

    private async void AttendanceRefreshButton_Click(object sender, RoutedEventArgs e) => await LoadAttendanceAsync();

    // ==================== P2-C2: ดูหน้าจอเครื่องเดียว = Live View เต็มจอ ====================
    // (แทน Screen View ที่ตัดแล้ว) ใช้ session ของ VncSessionPool ตัวเดียวกับ Live View ทั้งหมด

    /// <summary>
    /// ปุ่ม "ดูหน้าจอเครื่องนี้" (แผงข้างของ Clients) - ไปแท็บ Live View, รอให้เครื่องนั้นต่อ VNC ติด แล้วขยายเต็มจอ ·
    /// ล้างตัวกรองยกมือ/ออนไลน์/มีเหตุการณ์ก่อน เพื่อให้เครื่องนี้อยู่ใน grid แน่ ๆ · ออกจากเต็มจอแล้วกลับแท็บเดิม
    /// </summary>
    private async Task OpenLiveViewFullscreenAsync(ClientMachineDto client)
    {
        if (!client.IsOnline)
        {
            ToastService.Error($"{client.MachineName} ออฟไลน์ - ดูหน้าจอไม่ได้");
            return;
        }

        var origin = MainTabControl.SelectedItem as TabItem;
        _liveViewFilterHand = _liveViewFilterOnline = _liveViewFilterEvent = false;
        LiveViewFilterHandButton.IsChecked = false;
        LiveViewFilterOnlineButton.IsChecked = false;
        LiveViewFilterEventButton.IsChecked = false;

        if (!ReferenceEquals(MainTabControl.SelectedItem, LiveViewTabItem))
        {
            MainTabControl.SelectedItem = LiveViewTabItem; // MainTabControl_SelectionChanged เติม grid ให้เอง
        }
        else
        {
            SyncLiveViewGrid();
        }

        ToastService.Info($"กำลังเปิดหน้าจอ {client.MachineName}...");

        // รอ cell ของเครื่องนี้ต่อ VNC ติด (LAN ปกติใช้ไม่กี่วินาที · Tailscale อาจนานกว่า) - ไม่ค้าง UI เพราะ await
        var deadline = DateTime.UtcNow.AddSeconds(25);
        while (DateTime.UtcNow < deadline)
        {
            if (!ReferenceEquals(MainTabControl.SelectedItem, LiveViewTabItem))
            {
                return; // ครูสลับแท็บหนีไปแล้ว
            }

            if (_liveViewCells.TryGetValue(client.ClientGuid, out var cell))
            {
                if (cell.Handle is { Status: VncSessionStatus.Connected })
                {
                    if (!ReferenceEquals(origin, LiveViewTabItem))
                    {
                        _fullscreenReturnTab = origin;
                    }

                    ExpandLiveViewCell(client.ClientGuid);
                    return;
                }

                if (cell.Handle is { Status: VncSessionStatus.Failed })
                {
                    ToastService.Error($"เปิดหน้าจอ {client.MachineName} ไม่สำเร็จ - ดูสาเหตุที่ภาพย่อในแท็บ Live View");
                    return;
                }
            }

            await Task.Delay(200);
        }

        ToastService.Error(
            $"เปิดหน้าจอ {client.MachineName} ไม่ทัน 25 วินาที - เครื่องอาจไม่ตอบ หรือเปิดดูพร้อมกันเกินโควตา ({VncSessionPool.MaxConcurrentSessions} เครื่อง)");
    }

    /// <summary>
    /// SelectionChanged ของ Selector (TabControl/DataGrid/ComboBox ทุกตัวใช้ RoutedEvent ร่วมกัน) bubble
    /// ขึ้นมาจาก control ข้างในแท็บได้ (เช่น ClientsGrid) - เช็ค OriginalSource ตรงกับ MainTabControl เอง
    /// เท่านั้นถึงจะถือว่าเป็นการสลับแท็บจริง กันเรียก DisconnectVncView ผิดจังหวะ (เช่นแค่คลิกแถวใน DataGrid)
    /// </summary>
    private async void MainTabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, MainTabControl))
        {
            return;
        }

        // M0-3: กลุ่มที่มีหน้าที่เปิดอยู่ต้องกางเสมอ - คำนวณเมนูใหม่ทุกครั้งที่สลับหน้า
        ApplyNavMenu();

        // UI-15: เปลี่ยนหน้า = เนื้อหา fade + ยกขึ้น 6px (Motion.NormalMs) · ข้ามตอนเข้า Live View (เซลล์ภาพสดต้องไม่ถูก
        // ทำให้โปร่ง/เลื่อน) และตอนเลือกแท็บแรกสุดที่ยังไม่มีหน้าก่อนหน้า (RemovedItems ว่าง = เปิด Dashboard)
        if (e.RemovedItems.Count > 0
            && !e.AddedItems.Contains(LiveViewTabItem)
            && MainTabControl.Template.FindName("PageHost", MainTabControl) is FrameworkElement pageHost)
        {
            Motion.FadeRise(pageHost, 6);
        }

        // แผงขวา (inspector + หน้าย่อยใน SidePanel) อยู่ระดับ MainWindow ตั้งแต่ UI-4 จึงไม่หายไปเองพร้อม
        // แท็บเหมือนตอนเป็นส่วนหนึ่งของแท็บ Clients - ปิดทุกครั้งที่สลับแท็บ ไม่อย่างนั้นแผงของเครื่องค้าง
        // ทับหน้าอื่น (เจอตอนตรวจ UI-8, 2026-11-04) · ไม่ UnselectAll: กลับมาแท็บ Clients แล้วแถวที่เลือก
        // ยังอยู่ และ inspector เปิดกลับให้เอง
        if (e.RemovedItems.Count > 0)
        {
            _activeSidePanelReopen = null;
            (Window.GetWindow(this) as MainWindow)?.SidePanel.Close();
        }

        if (e.AddedItems.Contains(ClientsTabItem))
        {
            UpdateClientInspector();
        }

        // แผงข้อมูลเครื่องอยู่ในแท็บ Clients เท่านั้น - ออกจากแท็บแล้ว toast ไม่ต้องหลบอะไร
        UpdateToastOffset();

        if (e.RemovedItems.Contains(LiveViewTabItem) && !SettingsService.Current.Vnc.KeepLiveViewOpenOnTabLeave)
        {
            await CloseAllLiveViewSessionsAsync();
        }

        // UI-5 (2026-11-04): sync ทันทีตอนเข้าแท็บนี้ (ไม่ต้องรอรอบ auto-refresh 10 วิถัดไป) - ครอบคลุม
        // ทั้งกรณี KeepLiveViewOpenOnTabLeave=true (grid ยังมี cell ค้างอยู่ แค่ต้องรีเฟรชข้อมูล/เหตุการณ์
        // ล่าสุด) และกรณีปกติที่เพิ่ง CloseAllLiveViewSessionsAsync ไปหมาดๆ (grid ว่าง ต้องเติมใหม่ทั้งหมด)
        if (e.AddedItems.Contains(LiveViewTabItem))
        {
            await RefreshLiveViewAsync();
        }

        // Logs/Audit ถูกรวมเป็น LogsTabItem เดียว (WP3-5) - โหลด Audit ใหม่ตอนสลับเข้ามาที่แท็บนี้ถ้า
        // sub-tab ที่เหลือค้างไว้คือ Audit (เช่นสลับออกไปแท็บอื่นแล้วย้อนกลับมา)
        if (e.AddedItems.Contains(LogsTabItem) && _auditSubTabSelected)
        {
            await LoadActivityLogPageAsync();
        }

        if (e.AddedItems.Contains(AttendanceTabItem))
        {
            await LoadAttendanceAsync();
        }
    }

    /// <summary>
    /// UI-5 (2026-11-04): "หยุดดึงภาพทั้งหมดเมื่อออกจากแท็บหรือ minimize" ส่วน minimize - MainTabControl_
    /// SelectionChanged ดักแค่ "ออกจากแท็บ" ไม่ครอบคลุม minimize ทั้งหน้าต่าง (ยังอยู่แท็บ Live View เดิม
    /// แค่ไม่เห็นหน้าต่างเลย) ย่อ = ปิดทุก session เหมือนออกจากแท็บ (ไม่สน KeepLiveViewOpenOnTabLeave -
    /// ย่อหน้าต่างคือ "ไม่มีใครดูอยู่แน่ๆ" ต่างจากสลับแท็บที่ครูอาจแค่เหลือบไปดูแท็บอื่นแวบเดียว) คืนสภาพ
    /// (sync grid ใหม่) เองตอนขยายกลับมาถ้ายังอยู่แท็บนี้ - ไม่ต้องรอ auto-refresh รอบถัดไป
    /// </summary>
    private async void OnHostWindowStateChanged(object? sender, EventArgs e)
    {
        if (_hostWindow is null || MainTabControl.SelectedItem != LiveViewTabItem)
        {
            return;
        }

        if (_hostWindow.WindowState == WindowState.Minimized)
        {
            await CloseAllLiveViewSessionsAsync();
        }
        else
        {
            await RefreshLiveViewAsync();
        }
    }

    // ==================== UI-5 (2026-11-04): Live View grid - เลือกห้องแล้วเห็นทุกเครื่องทันที ====================

    /// <summary>เครื่องในห้อง(+ตัวกรอง)ที่เลือกไว้ตอนนี้ เรียงตามผังที่นั่งถ้ามี (SeatRow/SeatCol) ไม่มีให้เรียงชื่อเครื่อง - ดู roadmap WP UI-5</summary>
    private List<ClientMachineDto> ComputeLiveViewTargets()
    {
        IEnumerable<ClientMachineDto> source = _allClients;

        if (_liveViewFilterHand) source = source.Where(c => c.HasRaisedHand);
        if (_liveViewFilterOnline) source = source.Where(c => c.IsOnline);
        if (_liveViewFilterEvent) source = source.Where(HasRecentLiveViewEvent);

        // จัดกลุ่มตามห้องก่อนเสมอ (RoomId ?? int.MaxValue ดันเครื่อง "ยังไม่จัดห้อง" ไปท้ายสุด) แล้วค่อย
        // เรียงตามผังที่นั่งภายในห้องนั้น - สำคัญเฉพาะตอนเลือก "ทุกห้อง": SeatRow/SeatCol มีความหมายแค่
        // ภายในห้องเดียวกัน ถ้าเรียงข้ามห้องตรงๆ (ไม่กรุ๊ปห้องก่อน) เครื่องแถว 1 คอลัมน์ 1 ของห้อง 1 กับ
        // ห้อง 2 จะมาติดกันสลับกันไปทั้งกริด ดูสับสนมาก (เจอจริงตอนถ่ายภาพ --liveview-sample)
        return source
            .OrderBy(c => c.RoomId ?? int.MaxValue)
            .ThenBy(c => c.SeatRow ?? int.MaxValue)
            .ThenBy(c => c.SeatCol ?? int.MaxValue)
            .ThenBy(c => c.MachineName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private bool HasRecentLiveViewEvent(ClientMachineDto client) =>
        _liveViewRecentEventAt.TryGetValue(client.MachineName, out var at) && DateTime.UtcNow - at < LiveViewRecentEventWindow;

    private bool IsLiveViewClientInActiveExam(ClientMachineDto client) =>
        _liveViewExamClientGuids.Contains(client.ClientGuid);

    /// <summary>
    /// เติม/ลด cell ให้ตรงกับ ComputeLiveViewTargets ปัจจุบัน - เรียกทุกครั้งที่ห้อง/ตัวกรอง/_allClients
    /// เปลี่ยน แต่ทำงานจริงเฉพาะตอนแท็บ Live View กำลังแสดงอยู่ (กันเปิด VNC เบื้องหลังเครื่องที่ไม่มีใครดู -
    /// ดู roadmap "หยุดดึงภาพทั้งหมดเมื่อออกจากแท็บ") MaxConcurrentSessions จำกัดแค่เครื่อง "ออนไลน์" เท่านั้น
    /// (เครื่องออฟไลน์แค่โชว์ป้าย ไม่เปิด VNC session เลยไม่ควรไปแย่งโควตานี้)
    /// </summary>
    private void SyncLiveViewGrid()
    {
        if (MainTabControl.SelectedItem != LiveViewTabItem)
        {
            return;
        }

        var targets = ComputeLiveViewTargets();
        var targetGuids = targets.Select(c => c.ClientGuid).ToHashSet();

        foreach (var guid in _liveViewCells.Keys.Except(targetGuids).ToList())
        {
            RemoveLiveViewCellInternal(guid);
        }

        var cap = VncSessionPool.MaxConcurrentSessions;
        var onlineOpenCount = _liveViewCells.Values.Count(c => c.Client.IsOnline);
        var truncated = false;

        foreach (var client in targets)
        {
            if (_liveViewCells.TryGetValue(client.ClientGuid, out var existingCell))
            {
                UpdateLiveViewCellAppearance(existingCell, client);
                continue;
            }

            if (client.IsOnline && onlineOpenCount >= cap)
            {
                truncated = true;
                continue;
            }

            AddCellToGrid(client);
            if (client.IsOnline) onlineOpenCount++;
        }

        if (truncated)
        {
            ToastService.Info($"แสดงได้สูงสุด {cap} เครื่องพร้อมกัน - เครื่องออนไลน์ที่เหลือไม่แสดง (ปรับตัวกรอง/เลือกห้องให้แคบลง)");
        }

        LiveViewEmptyText.Visibility = _liveViewCells.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateLiveViewStatusAndButtonState();
    }

    /// <summary>เอา cell ออกจาก grid + ปิด VNC session ของมัน (ถ้ามี) + เคลียร์ selection/fullscreen ที่อาจผูกอยู่กับเครื่องนี้</summary>
    private void RemoveLiveViewCellInternal(string clientGuid)
    {
        if (_liveViewFullscreenClientGuid == clientGuid)
        {
            BackToGridButton_Click(this, new RoutedEventArgs());
        }

        _liveViewSelectedGuids.Remove(clientGuid);

        if (_liveViewCells.Remove(clientGuid, out var cell))
        {
            LiveViewGrid.Children.Remove(cell.Border);
        }

#if DEBUG
        if (PreviewMode)
        {
            return; // โหมดตรวจ UI ไม่เคยเปิด session จริงเลย (ดู AddCellToGrid) ไม่มีอะไรให้ปิด
        }
#endif
        _ = _liveViewPool.CloseAsync(clientGuid);
    }

    /// <summary>
    /// อัปเดต cell ที่เปิดอยู่แล้วให้ตรงกับข้อมูลล่าสุด (ชื่อนักเรียน/ยกมือ/สอบ/มีเหตุการณ์/ออนไลน์-ออฟไลน์) -
    /// เรียกทุกครั้งที่ SyncLiveViewGrid เจอว่า cell นี้ยังอยู่ในรายการเป้าหมาย ไม่สร้างใหม่ (กัน VNC
    /// session หลุดโดยไม่จำเป็นแค่เพราะข้อมูลอื่นเปลี่ยน)
    /// </summary>
    private void UpdateLiveViewCellAppearance(LiveViewCell cell, ClientMachineDto client)
    {
        var wasOnline = cell.Client.IsOnline;
        cell.Client = client;

        cell.TitleText.Text = client.HasActiveStudent
            ? $"{client.CurrentStudentName} · {client.MachineName}"
            : client.MachineName;

        cell.HandBadge.Visibility = client.HasRaisedHand ? Visibility.Visible : Visibility.Collapsed;
        cell.ExamBadge.Visibility = IsLiveViewClientInActiveExam(client) ? Visibility.Visible : Visibility.Collapsed;

        if (HasRecentLiveViewEvent(client))
        {
            // สีแดงตายตัวโดยเจตนา ไม่ผูกธีม - สัญญาณเตือน "มีเหตุการณ์" ต้องเด่นเท่ากันทั้งสองธีม
            cell.Border.BorderBrush = Brushes.Red;
            cell.Border.BorderThickness = new Thickness(3);
        }
        else
        {
            cell.Border.ClearValue(Border.BorderBrushProperty);
            cell.Border.SetResourceReference(Border.BorderBrushProperty, "Brush.Border.Default");
            cell.Border.BorderThickness = new Thickness(2);
        }

#if DEBUG
        if (PreviewMode)
        {
            return; // โหมดตรวจ UI ใช้ CreateLiveViewPreviewBitmap ตั้งค่าตอนสร้าง cell เท่านั้น ไม่เปิด/ปิด session จริง
        }
#endif

        if (client.IsOnline && !wasOnline)
        {
            cell.OfflineOverlay.Visibility = Visibility.Collapsed;
            _ = OpenLiveViewSessionAsync(client, cell);
        }
        else if (!client.IsOnline && wasOnline)
        {
            cell.OfflineOverlay.Visibility = Visibility.Visible;
            cell.StatusOverlayText.Visibility = Visibility.Collapsed;
            cell.Image.Source = null;
            cell.Bitmap = null;
            cell.Handle = null;
            _ = _liveViewPool.CloseAsync(client.ClientGuid);
        }
    }

    /// <summary>สร้าง cell ใหม่ลง grid - เครื่องออฟไลน์แสดงป้าย "ออฟไลน์" เฉยๆ ไม่เปิด VNC session (ไม่มีอะไรให้ต่อ และไม่ควรไปแย่งโควตา MaxConcurrentSessions ของเครื่องที่ดูได้จริง)</summary>
    private void AddCellToGrid(ClientMachineDto client)
    {
        var cell = CreateLiveViewCell(client);
        cell.Border.Width = LiveViewSizeSlider.Value;
        cell.Border.Height = Math.Round(LiveViewSizeSlider.Value * 0.68);
        LiveViewGrid.Children.Add(cell.Border);
        _liveViewCells[client.ClientGuid] = cell;
        ApplyLiveViewCellSizes();

        if (!client.IsOnline)
        {
            cell.OfflineOverlay.Visibility = Visibility.Visible;
            cell.StatusOverlayText.Visibility = Visibility.Collapsed;
            return;
        }

        cell.HandBadge.Visibility = client.HasRaisedHand ? Visibility.Visible : Visibility.Collapsed;
        cell.ExamBadge.Visibility = IsLiveViewClientInActiveExam(client) ? Visibility.Visible : Visibility.Collapsed;
        if (HasRecentLiveViewEvent(client))
        {
            cell.Border.BorderBrush = Brushes.Red;
            cell.Border.BorderThickness = new Thickness(3);
        }

#if DEBUG
        // UI-5 (2026-11-04, --liveview-sample): เครื่อง dev ไม่มี VNC ของนักเรียนจริง - ต่อ
        // VncSessionPool จริงไปก็ต่อไม่ติด (IP/port ปลอม) ได้แต่ "Connecting..." ค้าง ไม่เห็นภาพตัวอย่าง
        // เลย ใช้ bitmap สร้างในโค้ดแทนตามที่ orchestrator ขอ ไม่แตะ VncSessionPool จริงเลยในโหมดนี้
        if (PreviewMode)
        {
            cell.Image.Source = CreateLiveViewPreviewBitmap(client.MachineName);
            cell.StatusOverlayText.Visibility = Visibility.Collapsed;
            return;
        }
#endif

        _ = OpenLiveViewSessionAsync(client, cell);
    }

#if DEBUG
    /// <summary>UI-5 (2026-11-04): ภาพตัวอย่างสำหรับ --liveview-sample - วาดเป็น RenderTargetBitmap ธรรมดา (ไม่ใช่ WriteableBitmap เพราะไม่มี VNC rect เขียนทับทีละส่วนในโหมดนี้) สีขึ้นกับ hash ชื่อเครื่องเพื่อให้ cell แต่ละอันแยกแยะง่ายในภาพ</summary>
    private static ImageSource CreateLiveViewPreviewBitmap(string machineName)
    {
        var hue = (Math.Abs(machineName.GetHashCode()) % 360);
        var baseColor = HsvToColor(hue, 0.35, 0.55);

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(baseColor), null, new Rect(0, 0, 320, 200));
            var text = new FormattedText("ภาพหน้าจอ", System.Globalization.CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, new Typeface("Segoe UI"), 16,
                new SolidColorBrush(Color.FromArgb(220, 255, 255, 255)), 1.0);
            dc.DrawText(text, new Point(110, 92));
        }

        var bitmap = new RenderTargetBitmap(320, 200, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    private static Color HsvToColor(double h, double s, double v)
    {
        var c = v * s;
        var x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        var m = v - c;
        var (r, g, b) = h switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x)
        };
        return Color.FromRgb((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }
#endif

    /// <summary>
    /// เรียกจาก UI-thread continuation เสมอ (AddCellToGrid ไม่ผ่าน Task.Run) - เหมือน Step 4d
    /// ShowVncViewAsync เลยแตะ UI ตรงๆ ได้หลัง await โดยไม่ต้อง Dispatcher.Invoke เช็ค _liveViewCells
    /// ก่อนเสมอหลัง await กันกรณีผู้ใช้กด X เอา cell นี้ออกไปแล้วระหว่างที่ยังรอ connect อยู่ (ทิ้งผลลัพธ์
    /// ที่มาช้าไป ไม่งั้นจะไปแก้ cell ที่หลุดจาก grid ไปแล้ว)
    /// </summary>
    private async Task OpenLiveViewSessionAsync(ClientMachineDto client, LiveViewCell cell)
    {
        var (success, handle, failureReason) = await _liveViewPool.OpenAsync(client, VncViewMode.Thumbnail);

        if (!_liveViewCells.TryGetValue(client.ClientGuid, out var currentCell) || !ReferenceEquals(currentCell, cell))
        {
            return; // ถูกเอาออกจาก grid ไปแล้วระหว่างรอ (หรือถูกเพิ่มใหม่กลายเป็นคนละ cell object) - ทิ้งผลลัพธ์นี้
        }

        if (!success || handle is null)
        {
            cell.StatusOverlayText.Text = $"Failed: {failureReason}";
            cell.StatusOverlayText.Visibility = Visibility.Visible;
            return;
        }

        cell.Handle = handle;
        handle.StatusChanged += () => Dispatcher.Invoke(() => OnLiveViewStatusChanged(cell, handle));
        handle.RectangleDecoded += rect => OnLiveViewRectangleDecoded(cell, handle, rect);

        OnLiveViewStatusChanged(cell, handle);
    }

    private void OnLiveViewStatusChanged(LiveViewCell cell, VncSessionHandle handle)
    {
        cell.StatusOverlayText.Text = handle.Status switch
        {
            VncSessionStatus.Connecting => "Connecting...",
            VncSessionStatus.Connected => "",
            VncSessionStatus.Failed => $"Failed: {handle.FailureReason}",
            VncSessionStatus.Closed => "Closed",
            _ => ""
        };
        cell.StatusOverlayText.Visibility = string.IsNullOrEmpty(cell.StatusOverlayText.Text) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    /// เรียกจาก background thread ของ VncSessionHandle (RfbClient framebuffer loop) เสมอ - ต้อง
    /// marshal เข้า UI thread เองผ่าน Dispatcher (เหมือน Step 4d/4e ทุกจุด) ตัดสินใจว่าจะเขียนลง
    /// thumbnail bitmap ของ cell ใน grid หรือ fullscreen bitmap จาก _liveViewFullscreenClientGuid ปัจจุบัน
    /// - สร้าง/resize WriteableBitmap ใหม่ถ้ายังไม่มีหรือ mode เปลี่ยนไปจากตอนสร้างครั้งล่าสุด (สลับ
    /// Thumbnail/FullRes เปลี่ยนขนาดภาพเสมอ)
    /// </summary>
    private void OnLiveViewRectangleDecoded(LiveViewCell cell, VncSessionHandle handle, RfbRectangle rect)
    {
        if (rect.Width == 0 || rect.Height == 0)
        {
            return;
        }

        Dispatcher.Invoke(() =>
        {
            if (_liveViewFullscreenClientGuid == handle.Client.ClientGuid)
            {
                if (_liveViewFullscreenBitmap is null || _liveViewFullscreenBitmapMode != handle.Mode)
                {
                    var width = handle.DisplayWidth ?? rect.Width;
                    var height = handle.DisplayHeight ?? rect.Height;
                    _liveViewFullscreenBitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
                    _liveViewFullscreenBitmapMode = handle.Mode;
                    FullscreenImage.Source = _liveViewFullscreenBitmap;
                }

                if (!_fullscreenFrozen)
                {
                    WriteLiveViewRectSafely(_liveViewFullscreenBitmap, rect);
                }
            }
            else
            {
                if (cell.Bitmap is null || cell.BitmapMode != handle.Mode)
                {
                    var width = handle.DisplayWidth ?? rect.Width;
                    var height = handle.DisplayHeight ?? rect.Height;
                    cell.Bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
                    cell.BitmapMode = handle.Mode;
                    cell.Image.Source = cell.Bitmap;
                }

                WriteLiveViewRectSafely(cell.Bitmap, rect);
            }
        });
    }

    private static void WriteLiveViewRectSafely(WriteableBitmap bitmap, RfbRectangle rect)
    {
        if (rect.X + rect.Width > bitmap.PixelWidth || rect.Y + rect.Height > bitmap.PixelHeight)
        {
            return; // ขนาดยังไม่ตรงกับ mode ปัจจุบันพอดี (ไม่ควรเกิดได้จริงในทางทฤษฎี - กันไว้เฉยๆ)
        }

        var area = new Int32Rect(rect.X, rect.Y, rect.Width, rect.Height);
        bitmap.WritePixels(area, rect.PixelData, rect.Width * 4, 0);
    }

    /// <summary>ป้ายเล็กมุมบนของ cell (ยกมือ/สอบ) - พื้นหลัง/ข้อความกำหนดเองต่อป้าย เรียก Visibility.Collapsed ไว้ก่อนเสมอ (UpdateLiveViewCellAppearance/AddCellToGrid เป็นคนเปิด)</summary>
    private static Border CreateLiveViewBadge(string text, Color background)
    {
        return new Border
        {
            Background = new SolidColorBrush(background),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2, 6, 2),
            Margin = new Thickness(4, 0, 0, 0),
            Visibility = Visibility.Collapsed,
            Child = new TextBlock
            {
                Text = text,
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White
            }
        };
    }

    /// <summary>
    /// สร้าง UI ของ cell หนึ่งช่องใน grid แบบ code-behind - layer ซ้อนกันใน Grid เดียว: ภาพ -> ข้อความ
    /// สถานะกลางจอ -> overlay "ออฟไลน์" -> ป้ายชื่อเครื่อง/นักเรียนมุมล่าง -> ป้ายยกมือ/สอบมุมบน ->
    /// ปุ่มล็อก/ข้อความ (hover เท่านั้น) -> กรอบไฮไลต์ตอนถูกเลือก (บนสุด ไม่รับคลิกเอง - IsHitTestVisible=False)
    ///
    /// UI-5 (2026-11-04): ไม่มีปุ่ม X ลบออกจาก grid แบบ Step 4f เดิมอีกแล้ว - grid นี้ขับด้วยห้อง/ตัวกรอง
    /// ที่เลือกเท่านั้น (ดู SyncLiveViewGrid) เอาเครื่องออกคือเปลี่ยนห้อง/ตัวกรอง ไม่ใช่ปิดทีละเครื่อง
    /// </summary>
    private LiveViewCell CreateLiveViewCell(ClientMachineDto client)
    {
        var image = new Image { Stretch = Stretch.Uniform };

        var statusText = new TextBlock
        {
            Text = "Connecting...",
            Foreground = Brushes.White,
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 200
        };

        var titleText = new TextBlock
        {
            Text = client.MachineName,
            Foreground = Brushes.White,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(6, 3, 6, 3),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        var nameLabel = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(160, 0, 0, 0)),
            VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Child = titleText
        };

        // สีเดียวกับไฮไลต์แถวยกมือของแท็บ Clients (#FDF3E7 คือพื้นหลังจาง - ที่นี่ใช้สีเข้มเป็นพื้นป้ายแทน) /
        // "สอบ" ใช้สีเน้นของแอป (Brush.Accent.Default) แต่ป้ายต้องเป็นค่าคงที่ (ไม่ DynamicResource) เพราะ
        // สร้างจาก code-behind ครั้งเดียวตอน cell ถูกสร้าง - ธีมสลับได้โดยไม่ต้องสร้าง cell ใหม่จึงต้อง
        // เป็นสีที่ "ใช้ได้ทั้งสองธีม" อยู่แล้ว (ไม่ใช่ปัญหาจริงเพราะพื้นหลัง cell เป็น Black ตายตัวเหมือนกัน)
        var handBadge = CreateLiveViewBadge("ยกมือ", Color.FromRgb(0xE8, 0x8C, 0x1F));
        var examBadge = CreateLiveViewBadge("สอบ", Color.FromRgb(0x2A, 0x6F, 0xD6));
        var badgeRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 6, 6, 0)
        };
        badgeRow.Children.Add(handBadge);
        badgeRow.Children.Add(examBadge);

        var offlineOverlay = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(210, 20, 20, 20)),
            Visibility = Visibility.Collapsed,
            Child = new TextBlock
            {
                Text = "ออฟไลน์",
                Foreground = Brushes.White,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };

        // ปุ่มล็อก/ข้อความ (hover) - ข้อความธรรมดาแบบเดียวกับ "ล็อกหน้าจอ" ของ ActionPanelWindow ไม่ใช้
        // IconPresenter เพราะชุดไอคอนที่มี (Icons.xaml) ไม่มี "lock"/"message" ให้ใช้
        var lockButton = new Button
        {
            Content = "ล็อก", FontSize = 11, Padding = new Thickness(8, 4, 8, 4),
            Background = new SolidColorBrush(Color.FromArgb(200, 0, 0, 0)), Foreground = Brushes.White,
            BorderThickness = new Thickness(0), Tag = client.ClientGuid
        };
        lockButton.Click += LiveViewLockButton_Click;

        var messageButton = new Button
        {
            Content = "ข้อความ", FontSize = 11, Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(6, 0, 0, 0),
            Background = new SolidColorBrush(Color.FromArgb(200, 0, 0, 0)), Foreground = Brushes.White,
            BorderThickness = new Thickness(0), Tag = client.ClientGuid
        };
        messageButton.Click += LiveViewMessageButton_Click;

        var hoverPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };
        hoverPanel.Children.Add(lockButton);
        hoverPanel.Children.Add(messageButton);

        var selectionOverlay = new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x2A, 0x6F, 0xD6)),
            BorderThickness = new Thickness(3),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false
        };

        var overlayGrid = new Grid();
        overlayGrid.Children.Add(image);
        overlayGrid.Children.Add(statusText);
        overlayGrid.Children.Add(offlineOverlay);
        overlayGrid.Children.Add(nameLabel);
        overlayGrid.Children.Add(badgeRow);
        overlayGrid.Children.Add(hoverPanel);
        overlayGrid.Children.Add(selectionOverlay);

        var border = new Border
        {
            // Black คงไว้เป็นค่าตายตัวโดยเจตนา ไม่ใช่ token: นี่คือพื้นหลังของ "จอวิดีโอ" ที่ภาพ VNC letterbox
            // อยู่ข้างใน เหมือนขอบดำของจอทีวี - มันไม่ใช่ surface ของแอปและไม่ควรเปลี่ยนตามธีม เช่นเดียวกับ
            // ข้อความสีขาวที่ทับอยู่บนภาพด้านบน มีแต่ "ขอบ" เท่านั้นที่เป็นส่วนของ UI จริงจึงผูกกับธีม
            Background = Brushes.Black,
            BorderThickness = new Thickness(2),
            Margin = new Thickness(4),
            Child = overlayGrid,
            Cursor = Cursors.Hand
        };
        border.SetResourceReference(Border.BorderBrushProperty, "Brush.Border.Default");

        // hover แสดงปุ่มล็อก/ข้อความ - เฉพาะเครื่องออนไลน์เท่านั้น (เครื่องออฟไลน์ไม่มีอะไรให้ล็อก/ส่งข้อความ
        // ถึงจริงๆ และปุ่มจะไปทับกับข้อความ "ออฟไลน์" ที่อยู่กลาง cell เดียวกันพอดี - เจอจริงตอนถ่ายภาพ
        // --liveview-hover) อ่าน cellRef.Client.IsOnline สดทุกครั้งที่ hover ไม่ใช่ client ตัวแปรต้นฉบับ
        // ตอนสร้าง cell เพราะ UpdateLiveViewCellAppearance จะเปลี่ยน cellRef.Client เป็น DTO ตัวใหม่ทุกรอบ
        // auto-refresh (ออนไลน์/ออฟไลน์อาจสลับไปมาได้ระหว่างที่ cell เดิมยังอยู่ใน grid)
        LiveViewCell? cellRef = null;
        border.MouseEnter += (_, _) =>
        {
            if (cellRef?.Client.IsOnline == true)
            {
                hoverPanel.Visibility = Visibility.Visible;
            }
        };
        border.MouseLeave += (_, _) => hoverPanel.Visibility = Visibility.Collapsed;

        // Button.Click กิน MouseLeftButtonDown/Up ที่ trigger มันไปแล้ว (ButtonBase mark e.Handled ให้เอง)
        // เลยไม่ bubble มาถึง handler นี้ตอนกดปุ่มล็อก/ข้อความ - คลิกที่ไหนอื่นใน cell ตกไปที่นี่แทน
        border.MouseLeftButtonDown += (_, e) => OnLiveViewCellMouseDown(client.ClientGuid, e);

        var cell = new LiveViewCell
        {
            Border = border,
            Image = image,
            StatusOverlayText = statusText,
            Client = client,
            TitleText = titleText,
            HandBadge = handBadge,
            ExamBadge = examBadge,
            OfflineOverlay = offlineOverlay,
            SelectionOverlay = selectionOverlay,
            HoverPanel = hoverPanel
        };
        cellRef = cell;
        return cell;
    }

    /// <summary>
    /// คลิกใน cell หนึ่งช่อง - Ctrl+คลิก = toggle multi-select (ไม่ขยาย) · (ดับเบิลคลิกเคยเปิดแท็บ
    /// "Screen View" เต็ม (ShowVncViewAsync เดิม) · คลิกเดียวธรรมดา = ขยายเป็น fullscreen overlay ในแท็บ
    /// Live View เอง (ExpandLiveViewCell เดิม) - ดับเบิลคลิกจะเห็น "คลิกเดียว" trigger ก่อนสั้นๆ ด้วย (WPF
    /// ไม่มีทางแยกจังหวะคลิกแรกของดับเบิลคลิกออกจากคลิกเดียวจริงได้ล่วงหน้า) ยอมรับผลข้างเคียงนี้ไว้ - ไม่
    /// กระทบ session (RequestModeSwitch เรียกซ้ำได้ปลอดภัย) แค่เห็น fullscreen วาบขึ้นก่อนสลับแท็บ
    /// </summary>
    private void OnLiveViewCellMouseDown(string clientGuid, MouseButtonEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            ToggleLiveViewSelection(clientGuid);
            return;
        }

        // P2-C2: ดับเบิลคลิกเคยเปิด Screen View (ตัดแล้ว) - คลิกแรกขยายเต็มจออยู่แล้ว จึงไม่ทำอะไรเพิ่ม
        if (e.ClickCount >= 2)
        {
            return;
        }

        ExpandLiveViewCell(clientGuid);
    }

    private void ToggleLiveViewSelection(string clientGuid)
    {
        if (!_liveViewCells.TryGetValue(clientGuid, out var cell))
        {
            return;
        }

        if (_liveViewSelectedGuids.Remove(clientGuid))
        {
            cell.SelectionOverlay.Visibility = Visibility.Collapsed;
        }
        else
        {
            _liveViewSelectedGuids.Add(clientGuid);
            cell.SelectionOverlay.Visibility = Visibility.Visible;
        }

        UpdateLiveViewBulkActionsButton();
    }

    private void UpdateLiveViewBulkActionsButton()
    {
        LiveViewBulkActionsButton.IsEnabled = _liveViewSelectedGuids.Count > 0;
        LiveViewBulkActionsButton.Content = _liveViewSelectedGuids.Count > 0
            ? $"คำสั่ง... ({_liveViewSelectedGuids.Count})"
            : "คำสั่ง...";
    }

    /// <summary>ปุ่มล็อก (hover) ของ cell เดียว - ใช้ dialog เดิม LockScreenMessageWindow</summary>
    private async void LiveViewLockButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string clientGuid } || _allClients.FirstOrDefault(c => c.ClientGuid == clientGuid) is not { } client)
        {
            return;
        }

        await LockLiveViewMachineAsync(client);
    }

    /// <summary>ล็อกจอเครื่องเดียว (ปุ่ม hover ของ cell + ปุ่มบนแถบเต็มจอ) - ผลแสดงผ่าน <see cref="ReportLiveView"/></summary>
    private async Task LockLiveViewMachineAsync(ClientMachineDto client)
    {
        var mainWindow = (MainWindow)Window.GetWindow(this)!;
        var dialog = new LockScreenMessageWindow();
        dialog.ResultChosen += r => mainWindow.DialogHost.CloseTop(r);
        var confirmed = await mainWindow.DialogHost.ShowAsync<bool>(dialog);
        if (!confirmed)
        {
            return;
        }

        var success = await _apiClient.SendCommandAsync(client.ClientGuid, "LockWorkstation", new { message = dialog.Message });
        ReportLiveView(success, success
            ? $"ล็อกจอ {client.MachineName} แล้ว"
            : $"ล็อกจอ {client.MachineName} ไม่สำเร็จ - เครื่องอาจออฟไลน์");
    }

    /// <summary>ปุ่มข้อความ (hover) ของ cell เดียว - ใช้ dialog เดิม BroadcastMessageWindow เหมือนปุ่ม "ส่งข้อความ" ของแท็บ Clients</summary>
    private async void LiveViewMessageButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string clientGuid } || _allClients.FirstOrDefault(c => c.ClientGuid == clientGuid) is not { } client)
        {
            return;
        }

        await MessageLiveViewMachineAsync(client);
    }

    private async Task MessageLiveViewMachineAsync(ClientMachineDto client)
    {
        var mainWindow = (MainWindow)Window.GetWindow(this)!;
        var dialog = new BroadcastMessageWindow(1);
        dialog.ResultChosen += r => mainWindow.DialogHost.CloseTop(r);
        var confirmed = await mainWindow.DialogHost.ShowAsync<bool>(dialog);
        if (!confirmed)
        {
            return;
        }

        var targets = dialog.SendToAll ? _allClients : [client];
        var payload = new
        {
            message = dialog.MessageText,
            title = string.IsNullOrEmpty(dialog.MessageTitle) ? null : dialog.MessageTitle
        };

        var successCount = 0;
        foreach (var target in targets)
        {
            if (await _apiClient.SendCommandAsync(target.ClientGuid, "BroadcastMessage", payload)) successCount++;
        }

        ReportLiveView(successCount == targets.Count, successCount == targets.Count
            ? $"ส่งข้อความแล้ว {successCount} เครื่อง"
            : $"ส่งข้อความสำเร็จ {successCount}/{targets.Count} เครื่อง - เครื่องที่เหลืออาจออฟไลน์");
    }

    /// <summary>คลิกที่ thumbnail ใน grid - สลับ session นั้นเป็น FullRes mode (ไม่ reconnect) แล้วแสดง full-screen overlay ทับทั้งหน้า Dashboard</summary>
    private void ExpandLiveViewCell(string clientGuid)
    {
        if (!_liveViewCells.TryGetValue(clientGuid, out var cell) || cell.Handle is not { Status: VncSessionStatus.Connected } handle)
        {
            return; // ยังไม่ connect เสร็จ (ยัง Connecting/Failed) - ขยายไม่ได้
        }

        _liveViewFullscreenClientGuid = clientGuid;
        _liveViewFullscreenBitmap = null;
        _liveViewFullscreenBitmapMode = null;
        FullscreenImage.Source = null;
        FullscreenStatusText.Text = "";

        // เข้าเต็มจอทุกครั้ง: ดูอย่างเดียว (ไม่ส่งเมาส์/คีย์บอร์ด) · ไม่บล็อกอินพุตนักเรียน · ภาพไม่นิ่ง -
        // ไม่สืบทอด state จากเครื่องก่อนหน้า
        _targetInputBlocked = false;
        SetToggleTargetInputButtonVisual(blocked: false);
        SetFullscreenControl(false);
        _fullscreenFrozen = false;
        FullscreenFreezeToggle.IsChecked = false;

        EnterFullscreenChrome(cell.Client);
        LiveViewFullscreenOverlay.Visibility = Visibility.Visible;

        // ต้อง focus หลัง Visibility=Visible เท่านั้น (ตอน Collapsed element ไม่มี layout/ไม่ใช่ส่วนหนึ่ง
        // ของ focus scope จริง) ใช้ Dispatcher.InvokeAsync (Input priority) แทนเรียก Focus() ตรงๆ เพื่อรอ
        // ให้ layout pass ของการเปลี่ยน Visibility เสร็จก่อนจริงๆ - ดู
        // LiveViewFullscreenOverlay_IsKeyboardFocusWithinChanged ที่ดึง focus กลับมาอัตโนมัติถ้าโดน
        // popup/element อื่นแย่ง focus ไประหว่างที่ยังอยู่ใน fullscreen mode
        Dispatcher.InvokeAsync(() => Keyboard.Focus(LiveViewFullscreenOverlay), DispatcherPriority.Input);

        handle.RequestModeSwitch(VncViewMode.FullRes);
    }

    /// <summary>
    /// P2-C2: ส่วน "เปลือก" ของเต็มจอ - ชื่อ/นักเรียนบนแถบ, toast ถูกกั้นโดย ToastService.Suppressed ที่ผูกกับ overlay (error ที่ค้างอยู่
    /// จะโผล่ตอนออก), เริ่มจับเวลาจางแถบ
    /// </summary>
    private void EnterFullscreenChrome(ClientMachineDto client)
    {
        FullscreenHeaderText.Text = client.MachineName;
        FullscreenSubText.Text = client.HasActiveStudent ? client.StudentDisplayText : string.Empty;
        UpdateFullscreenNavButtons();
        SetFullscreenBarVisible(true);
        RestartFullscreenBarTimer();
    }

    /// <summary>ออกจากเต็มจอทุกทาง (กลับ grid / เอา cell ออก / ปิดแท็บ / ปิดโปรแกรม) - คืน toast + หยุดจับเวลาแถบ</summary>
    private void LeaveFullscreenChrome()
    {
        _fullscreenBarTimer?.Stop();
        FullscreenBar.BeginAnimation(OpacityProperty, null);
        FullscreenBar.Opacity = 1;
        FullscreenBar.IsHitTestVisible = true;
        _fullscreenFrozen = false;
        _fullscreenControlEnabled = false;
    }

    /// <summary>กลับไป grid - สลับ mode คืนเป็น Thumbnail (ไม่ reconnect) แล้วซ่อน overlay เครื่องอื่นใน grid ไม่ถูกแตะเลย (ไม่ต้อง reconnect)</summary>
    private void BackToGridButton_Click(object sender, RoutedEventArgs e)
    {
        if (_liveViewFullscreenClientGuid is not null &&
            _liveViewCells.TryGetValue(_liveViewFullscreenClientGuid, out var cell) &&
            cell.Handle is { } handle)
        {
            handle.RequestModeSwitch(VncViewMode.Thumbnail);
        }

        ReleaseFullscreenInputState();

        _liveViewFullscreenClientGuid = null;
        _liveViewFullscreenBitmap = null;
        _liveViewFullscreenBitmapMode = null;
        FullscreenImage.Source = null;

        LiveViewFullscreenOverlay.Visibility = Visibility.Collapsed;
        LeaveFullscreenChrome();

        // เข้ามาจากแท็บอื่น (เช่นกด "ดูหน้าจอเครื่องนี้" ใน Clients) = กลับไปที่แท็บนั้น
        if (_fullscreenReturnTab is { } back)
        {
            _fullscreenReturnTab = null;
            MainTabControl.SelectedItem = back;
        }
    }

    // ==================== P2-C2: แถบคำสั่งลอยของเต็มจอ ====================

    /// <summary>เปิด/ปิดแถบ (จาง 200 ms) - ปิดแล้วต้องไม่รับคลิก (ไม่ให้ปุ่มที่มองไม่เห็นบังเมาส์ที่ควบคุมเครื่องนักเรียน)</summary>
    private void SetFullscreenBarVisible(bool visible)
    {
        FullscreenBar.IsHitTestVisible = visible;
        var target = visible ? 1d : 0d;
        FullscreenBar.BeginAnimation(OpacityProperty, null);
        if (OnionProcOparetor.UI.Services.Motion.ForceDisabled)
        {
            FullscreenBar.Opacity = target;
            return;
        }

        FullscreenBar.BeginAnimation(OpacityProperty, new DoubleAnimation(target, TimeSpan.FromMilliseconds(200))
        {
            FillBehavior = FillBehavior.HoldEnd
        });
    }

    private void RestartFullscreenBarTimer()
    {
        _fullscreenBarTimer ??= CreateFullscreenBarTimer();
        _fullscreenBarTimer.Stop();
        _fullscreenBarTimer.Start();
    }

    private System.Windows.Threading.DispatcherTimer CreateFullscreenBarTimer()
    {
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (_liveViewFullscreenClientGuid is null)
            {
                return;
            }

            // เมาส์อยู่บนแถบ (กำลังจะกดปุ่ม) หรือกำลังพิมพ์/เปิด dialog จากแถบ = ยังไม่หาย
            if (FullscreenBar.IsMouseOver)
            {
                timer.Start();
                return;
            }

            SetFullscreenBarVisible(false);
        };
        return timer;
    }

    /// <summary>
    /// เมาส์ขยับในเต็มจอ: แถบกำลังโชว์ = นับ 3 วิใหม่ · แถบหายอยู่ = โผล่กลับเฉพาะตอนเมาส์ไปขอบบน (80 px)
    /// (ขยับกลางจอระหว่างควบคุมเครื่องนักเรียนไม่ทำให้แถบโผล่มาบังภาพ)
    /// </summary>
    private void LiveViewFullscreenOverlay_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_liveViewFullscreenClientGuid is null)
        {
            return;
        }

        if (FullscreenBar.IsHitTestVisible)
        {
            RestartFullscreenBarTimer();
            return;
        }

        if (e.GetPosition(LiveViewFullscreenOverlay).Y <= 80)
        {
            SetFullscreenBarVisible(true);
            RestartFullscreenBarTimer();
        }
    }

    /// <summary>ปุ่มเครื่องก่อน/ถัดไปใช้ได้เมื่อมีเครื่องอื่นที่ต่อ VNC ติดอยู่ใน grid อย่างน้อยหนึ่งเครื่อง</summary>
    private void UpdateFullscreenNavButtons()
    {
        var any = GetFullscreenNeighbours().Count > 1;
        FullscreenPrevButton.IsEnabled = any;
        FullscreenNextButton.IsEnabled = any;
    }

    /// <summary>เครื่องที่ต่อ VNC ติดใน grid ตามลำดับเดียวกับที่เห็นในแท็บ Live View (ห้อง → ที่นั่ง → ชื่อ)</summary>
    private List<string> GetFullscreenNeighbours() =>
        ComputeLiveViewTargets()
            .Select(c => c.ClientGuid)
            .Where(g => _liveViewCells.TryGetValue(g, out var c) && c.Handle is { Status: VncSessionStatus.Connected })
            .ToList();

    private void SwitchFullscreenBy(int step)
    {
        if (_liveViewFullscreenClientGuid is not { } current)
        {
            return;
        }

        var list = GetFullscreenNeighbours();
        if (list.Count < 2)
        {
            return;
        }

        var index = list.IndexOf(current);
        var next = list[((index < 0 ? 0 : index) + step + list.Count) % list.Count];

        // เครื่องเดิมคืน mode เป็นภาพย่อ (ไม่ reconnect) · เคลียร์สถานะอินพุต (ปุ่มเมาส์ค้าง/บล็อกอินพุต) ขณะ guid เดิมยังอยู่
        if (_liveViewCells.TryGetValue(current, out var oldCell) && oldCell.Handle is { } oldHandle)
        {
            oldHandle.RequestModeSwitch(VncViewMode.Thumbnail);
        }

        ReleaseFullscreenInputState();
        ExpandLiveViewCell(next);
    }

    private void FullscreenPrevButton_Click(object sender, RoutedEventArgs e) => SwitchFullscreenBy(-1);

    private void FullscreenNextButton_Click(object sender, RoutedEventArgs e) => SwitchFullscreenBy(+1);

    private void SetFullscreenControl(bool enabled)
    {
        _fullscreenControlEnabled = enabled;
        FullscreenControlToggle.IsChecked = enabled;
        // ควบคุมอยู่ Esc ถูกส่งไปเครื่องนักเรียน (ออกจากเต็มจอด้วยปุ่ม) · ดูอย่างเดียว Esc = ออกจากเต็มจอ
        FullscreenExitButton.Content = enabled ? "ออกจากเต็มจอ" : "ออกจากเต็มจอ (Esc)";
    }

    private void FullscreenControlToggle_Click(object sender, RoutedEventArgs e)
    {
        var enable = FullscreenControlToggle.IsChecked == true;
        if (!enable)
        {
            // ปิดกลางทาง: ปล่อยปุ่มเมาส์ที่อาจกดค้างอยู่บนเครื่องนักเรียน (ไม่ปล่อยบล็อกอินพุต - ครูตั้งเองด้วยปุ่มของมัน)
            ReleaseHeldMouseButton();
        }

        SetFullscreenControl(enable);
        Dispatcher.InvokeAsync(() => Keyboard.Focus(LiveViewFullscreenOverlay), DispatcherPriority.Input);
    }

    private void FullscreenFreezeToggle_Click(object sender, RoutedEventArgs e)
    {
        _fullscreenFrozen = FullscreenFreezeToggle.IsChecked == true;
    }

    /// <summary>ผลของปุ่มบนแถบเต็มจอ - แสดงบนแถบเอง (เต็มจอไม่มี toast) ส่วนนอกเต็มจอใช้ toast ปกติ</summary>
    private void ReportLiveView(bool ok, string message)
    {
        if (_liveViewFullscreenClientGuid is not null)
        {
            FullscreenStatusText.Foreground = ok
                ? new SolidColorBrush(Color.FromRgb(0x8B, 0xE0, 0x8B))
                : new SolidColorBrush(Color.FromRgb(0xFF, 0x8A, 0x80));
            FullscreenStatusText.Text = message;
            SetFullscreenBarVisible(true);
            RestartFullscreenBarTimer();
            return;
        }

        if (ok)
        {
            ToastService.Success(message);
        }
        else
        {
            ToastService.Error(message);
        }
    }

    private ClientMachineDto? FullscreenClient() =>
        _liveViewFullscreenClientGuid is { } guid ? _allClients.FirstOrDefault(c => c.ClientGuid == guid) : null;

    private async void FullscreenLockButton_Click(object sender, RoutedEventArgs e)
    {
        if (FullscreenClient() is { } client)
        {
            await LockLiveViewMachineAsync(client);
        }
    }

    private async void FullscreenMessageButton_Click(object sender, RoutedEventArgs e)
    {
        if (FullscreenClient() is { } client)
        {
            await MessageLiveViewMachineAsync(client);
        }
    }

    /// <summary>
    /// Toggle target input: กันนักเรียนแย่งเมาส์/คีย์บอร์ดขณะครูควบคุมผ่าน full-screen VNC (ดู
    /// PhysicalInputBlocker ฝั่ง AgentTray) - ไม่ optimistic update ปุ่ม รอผลจริงของ SendCommandAsync
    /// ก่อนสลับ state/ปุ่ม เพราะถ้า command ส่งไม่ถึงจริง (เช่น server หลุด) ต้องรู้ตัวว่ายัง
    /// unblocked/blocked อยู่เหมือนเดิม ไม่ใช่เข้าใจผิดว่าสำเร็จไปแล้ว
    /// </summary>
    private async void ToggleTargetInputButton_Click(object sender, RoutedEventArgs e)
    {
        if (_liveViewFullscreenClientGuid is null)
        {
            return; // ไม่ได้อยู่ใน fullscreen แล้ว (เช่น ออกไปพอดีระหว่างรอ event ก่อนหน้า) - เป็น no-op
        }

        var clientGuid = _liveViewFullscreenClientGuid;
        var wantBlocked = !_targetInputBlocked;

        ToggleTargetInputButton.IsEnabled = false;
        var success = await _apiClient.SendCommandAsync(
            clientGuid, wantBlocked ? "BlockTargetInput" : "UnblockTargetInput", null);
        ToggleTargetInputButton.IsEnabled = true;

        if (!success)
        {
            ReportLiveView(false, wantBlocked
                ? "บล็อก input ไม่สำเร็จ - ลองใหม่อีกครั้ง"
                : "คืนสิทธิ์ input ไม่สำเร็จ - ลองใหม่อีกครั้ง");
            return;
        }

        // เช็คซ้ำว่ายังอยู่เครื่องเดิม/fullscreen อยู่ไหม (กันกรณีครูออกจาก fullscreen ไปแล้วระหว่างรอ
        // SendCommandAsync - ReleaseFullscreenInputState จัดการ reset state ไปแล้ว ไม่ควรทับกลับ)
        if (_liveViewFullscreenClientGuid != clientGuid)
        {
            return;
        }

        _targetInputBlocked = wantBlocked;
        FullscreenStatusText.Text = "";
        SetToggleTargetInputButtonVisual(_targetInputBlocked);
    }

    private void SetToggleTargetInputButtonVisual(bool blocked)
    {
        // ป้ายบอกสิ่งที่จะเกิดถ้ากด ไม่ใช่สถานะปัจจุบัน - ตอนกำลังบล็อกอยู่ ปุ่มจึงเขียนว่า "คืน..."
        ToggleTargetInputButton.Content = blocked
            ? "คืนเมาส์/คีย์บอร์ดให้นักเรียน"
            : "บล็อกเมาส์/คีย์บอร์ดนักเรียน";
        ToggleTargetInputButton.Style = (Style)FindResource("FsBarButton");
        ToggleTargetInputButton.Background = blocked
            ? new SolidColorBrush(Color.FromRgb(0xB4, 0x23, 0x18))
            : new SolidColorBrush(Color.FromRgb(0x2B, 0x2F, 0x36));
    }

    /// <summary>
    /// เรียกทุกครั้งก่อนออกจาก fullscreen mode ไม่ว่าทางไหน (BACK TO GRID, เอา cell ออกจาก grid ระหว่าง
    /// fullscreen, ปิดแท็บ LIVE VIEW, ปิด Dashboard) - เคลียร์ mouse capture ที่อาจค้างอยู่ + force-release
    /// ปุ่มเมาส์ที่กำลังกดค้างอยู่บน target ก่อนเสมอ (กัน "stuck mouse-down" ถ้าครูออกจาก fullscreen กลางที่
    /// ยังลาก-วางไฟล์อยู่พอดี - หลังจากนี้จะไม่มีทางส่ง MouseUp ให้ target รู้ตัวได้อีกแล้ว) เทียบเท่ากับการ
    /// "unbind input event" ที่ขอ - แต่ทำผ่านการเคลียร์ state (GetFullscreenHandle คืน null ทันทีหลัง
    /// _liveViewFullscreenClientGuid = null) แทนการ +=/-= event handler จริง เพราะ handler ทุกตัวผูกแบบ
    /// static ไว้ใน XAML ครั้งเดียวอยู่แล้ว (ไม่ subscribe ใหม่ต่อ session) - ปลอดภัยกว่า (ไม่มีจุดไหนลืม
    /// unsubscribe ได้เลย) และให้ผลลัพธ์เดียวกันทุกประการ: หลังเรียกจุดนี้แล้ว event ทุกตัวที่ยิงมาจะเป็น
    /// no-op ทันทีเพราะ resolve handle ไม่ได้อีกต่อไป
    /// </summary>
    private void ReleaseFullscreenInputState()
    {
        if (FullscreenImage.IsMouseCaptured)
        {
            FullscreenImage.ReleaseMouseCapture();
        }

        ReleaseHeldMouseButton();

        // ออกจาก fullscreen ต้องคืนสิทธิ์ physical input ให้นักเรียนเสมอ ไม่ว่าจะออกทางไหน (ทางเดียวกับ
        // path นี้ครอบคลุมอยู่แล้ว - BACK TO GRID/เอา cell ออก/ปิดแท็บ/ปิด Dashboard) fire-and-forget
        // เพราะเป็น cleanup ตอนกำลังจะออกจาก fullscreen แล้ว ไม่ควร block UI รอผลลัพธ์ - ยังมี failsafe
        // ฝั่ง AgentTray (VncProcessManager.Stopped ตอน RequestModeSwitch(Thumbnail) ไม่ได้ปิด VNC session
        // จริงๆ ก็จริง แต่ path หลักที่ปิด VNC session จริงคือ CloseAsync/CloseAllAsync ซึ่งเรียกหลัง
        // ReleaseFullscreenInputState เสมอ - ดู RemoveLiveViewCellInternal/CloseAllLiveViewSessionsAsync)
        // เผื่อ command นี้ส่งไม่ถึงจริงๆ
        if (_targetInputBlocked && _liveViewFullscreenClientGuid is not null)
        {
            _ = _apiClient.SendCommandAsync(_liveViewFullscreenClientGuid, "UnblockTargetInput", null);
        }

        _targetInputBlocked = false;
        SetToggleTargetInputButtonVisual(blocked: false);
    }

    /// <summary>UI-5 (2026-11-04): เหลือแค่สถานะ "เปิดอยู่ N/cap เครื่อง" - ปุ่มเพิ่มเครื่องแบบเดิม (AddSelectedToGridButton) หายไปแล้ว เพราะ grid นี้ขับด้วยห้อง/ตัวกรองอัตโนมัติ (ดู SyncLiveViewGrid)</summary>
    /// <summary>ปล่อยปุ่มเมาส์ที่กดค้างอยู่บนเครื่องนักเรียน (กัน "stuck mouse-down") - ใช้ตอนออกเต็มจอ/ปิดโหมดควบคุมกลางทาง</summary>
    private void ReleaseHeldMouseButton()
    {
        if (FullscreenImage.IsMouseCaptured)
        {
            FullscreenImage.ReleaseMouseCapture();
        }

        if (_fullscreenMouseButtonDown is { } stuckButton &&
            _liveViewFullscreenClientGuid is not null &&
            _liveViewCells.TryGetValue(_liveViewFullscreenClientGuid, out var stuckCell) &&
            stuckCell.Handle is { } stuckHandle)
        {
            _ = stuckHandle.SendMouseButtonAsync(stuckButton, isDown: false, _fullscreenLastMouseX, _fullscreenLastMouseY);
        }

        _fullscreenMouseButtonDown = null;
    }

    private void UpdateLiveViewStatusAndButtonState()
    {
        var onlineOpenCount = _liveViewCells.Values.Count(c => c.Client.IsOnline);
        LiveViewStatusText.Text = $"แสดง {_liveViewCells.Count} เครื่อง (เปิดจอ {onlineOpenCount}/{VncSessionPool.MaxConcurrentSessions})";
    }

    /// <summary>เรียกตอนออกจากแท็บ LIVE VIEW หรือปิด Dashboard - dispose ทุก session ใน grid ให้ครบ (ตามที่ตกลง) รวมถึงปิด full-screen overlay ถ้ากำลังเปิดอยู่พอดี</summary>
    private async Task CloseAllLiveViewSessionsAsync()
    {
        if (_liveViewFullscreenClientGuid is not null)
        {
            ReleaseFullscreenInputState();
            _liveViewFullscreenClientGuid = null;
            _liveViewFullscreenBitmap = null;
            _liveViewFullscreenBitmapMode = null;
            FullscreenImage.Source = null;
            LiveViewFullscreenOverlay.Visibility = Visibility.Collapsed;
            LeaveFullscreenChrome();
            _fullscreenReturnTab = null;
        }

        LiveViewGrid.Children.Clear();
        _liveViewCells.Clear();
        _liveViewSelectedGuids.Clear();
        UpdateLiveViewBulkActionsButton();

        await _liveViewPool.CloseAllAsync();
        UpdateLiveViewStatusAndButtonState();
    }

    /// <summary>
    /// เรียกตอนเข้าแท็บ Live View ครั้งแรก/ทุกรอบ auto-refresh ที่แท็บนี้กำลังแสดงอยู่ - โหลดข้อมูลเสริม
    /// (เหตุการณ์ล่าสุดสำหรับขอบแดง/ตัวกรอง "มีเหตุการณ์") แล้ว sync grid ตามห้อง/ตัวกรองปัจจุบัน
    /// _liveViewExamClientGuids ไม่ได้โหลดที่นี่ (มาจาก LoadAllDataAsync อยู่แล้วทุกรอบ auto-refresh)
    /// </summary>
    private async Task RefreshLiveViewAsync()
    {
        try
        {
            await RefreshLiveViewRecentEventsAsync();
        }
        catch (Exception ex)
        {
            // ไม่ critical - sync grid ต่อได้แม้ไม่มีข้อมูล "มีเหตุการณ์" รอบนี้ (แค่ขอบแดง/ตัวกรองนี้จะไม่ทันสมัย)
            ConsoleDiagnostics.WriteLine($"RefreshLiveViewAsync: โหลดเหตุการณ์ล่าสุดไม่สำเร็จ - {ex.GetType().Name}: {ex.Message}");
        }

        SyncLiveViewGrid();
    }

    /// <summary>รวม "มีเหตุการณ์" จาก 3 แหล่งเดียวกับ DashboardHomePage.BuildRecentEventsAsync (ปิดโปรแกรม/บล็อกเว็บ/เครื่องหลุด) แต่เก็บแค่เวลาล่าสุดต่อเครื่องแทนรายการเต็ม (ใช้แค่ตัดสินขอบแดง/ตัวกรอง)</summary>
    private async Task RefreshLiveViewRecentEventsAsync()
    {
        var logs = await _apiClient.GetLogsAsync(take: 30);
        foreach (var log in logs.Where(l => !string.Equals(l.ActionTaken, "Allowed", StringComparison.OrdinalIgnoreCase)))
        {
            MarkLiveViewEvent(log.MachineName, log.Timestamp);
        }

        var blockedVisits = await _apiClient.GetWebVisitsAsync(blockedOnly: true, pageSize: 10);
        foreach (var visit in blockedVisits.Items)
        {
            MarkLiveViewEvent(visit.MachineName, visit.VisitedAt);
        }

        var connectivity = await _apiClient.GetActivityLogAsync(category: "AgentConnectivity", pageSize: 10);
        foreach (var entry in connectivity.Items.Where(a => a.TargetMachineName is not null))
        {
            MarkLiveViewEvent(entry.TargetMachineName!, entry.Timestamp);
        }
    }

    private void MarkLiveViewEvent(string machineName, DateTime at)
    {
        if (!_liveViewRecentEventAt.TryGetValue(machineName, out var existing) || at > existing)
        {
            _liveViewRecentEventAt[machineName] = at;
        }
    }

    // ==================== Step 4h: Live View full-screen input capture ====================
    // เมาส์/คีย์บอร์ดจริงของครูควบคุมเครื่อง target ที่กำลัง fullscreen อยู่ - handler ทุกตัวผูกแบบ static
    // ไว้ใน XAML ครั้งเดียว (ไม่ subscribe/unsubscribe ต่อ session) แล้ว resolve handle ปัจจุบันจาก
    // _liveViewFullscreenClientGuid ทุกครั้งที่ event ยิง (เหมือน GetFullscreenHandle ด้านล่าง) - ถ้า
    // clientGuid เป็น null หรือ session ไม่ Connected แล้ว handler กลายเป็น no-op ทันที (ดู
    // ReleaseFullscreenInputState สำหรับ cleanup ตอนออกจาก fullscreen)

    /// <summary>คืน handle ของเครื่องที่กำลัง fullscreen อยู่ตอนนี้ - null ถ้าไม่ได้อยู่ใน fullscreen mode หรือ session หลุดไปแล้ว (Connecting/Failed/Closed)</summary>
    private VncSessionHandle? GetFullscreenHandle() =>
        _fullscreenControlEnabled &&
        _liveViewFullscreenClientGuid is not null &&
        _liveViewCells.TryGetValue(_liveViewFullscreenClientGuid, out var cell) &&
        cell.Handle is { Status: VncSessionStatus.Connected } handle
            ? handle
            : null;

    /// <summary>
    /// แปลงพิกัดคลิก/ขยับเมาส์บน FullscreenImage (พิกัดจอ Console) กลับเป็นพิกัดจริงของ target -
    /// Stretch="Uniform" ทำให้ภาพถูกวาดแบบรักษาสัดส่วนอยู่กึ่งกลางของ Image control เสมอ (WPF default
    /// behavior) เกิด letterbox แถบดำถ้าอัตราส่วนไม่ตรงกัน (เช่น target 1920x1080 แต่พื้นที่แสดงผลเป็น
    /// สี่เหลี่ยมจัตุรัสกว่า) - ต้องคำนวณ offset ของ letterbox ด้วย ไม่ใช่แค่ scale เฉยๆ
    ///
    /// clampToImage=true: บังคับพิกัดให้อยู่ในขอบเขตภาพเสมอ (ไม่มีทาง return false) ใช้กับ MouseMove/MouseUp
    /// เพราะระหว่างลาก (drag) เมาส์อาจขยับ/ปล่อยออกนอกขอบภาพเล็กน้อยได้ (โดยเฉพาะเมื่อ capture ไว้ - ดู
    /// FullscreenImage_PreviewMouseDown) ต้องยังส่งพิกัดที่ clamp ไว้ที่ขอบแทนที่จะ drop event ทิ้งไปเฉยๆ
    /// (ไม่งั้น drag/scroll จะรู้สึกกระตุกหรือ drag ค้างไม่จบ)
    ///
    /// clampToImage=false: return false ถ้าคลิกอยู่ในแถบดำ (นอกภาพจริง) ใช้กับ MouseDown เท่านั้น - ไม่อยาก
    /// ให้คลิกที่แถบดำ (ซึ่งไม่ตรงกับตำแหน่งใดบน target เลย) กลายเป็นคลิกที่ขอบจอ target โดยไม่ตั้งใจ
    /// </summary>
    private bool TryMapFullscreenPointToTarget(Point consolePoint, VncSessionHandle handle, bool clampToImage, out ushort targetX, out ushort targetY)
    {
        targetX = 0;
        targetY = 0;

        var displayWidth = handle.DisplayWidth;
        var displayHeight = handle.DisplayHeight;
        if (displayWidth is not > 0 || displayHeight is not > 0)
        {
            return false; // ยังไม่รู้ resolution จริงของ target (ยังไม่ได้ ServerInit/ยังไม่ connected)
        }

        var sourceWidth = displayWidth.Value;
        var sourceHeight = displayHeight.Value;

        var containerWidth = FullscreenImage.ActualWidth;
        var containerHeight = FullscreenImage.ActualHeight;
        if (containerWidth <= 0 || containerHeight <= 0)
        {
            return false; // ยังไม่ผ่าน layout pass (เพิ่ง Visibility=Visible ไปหมาดๆ)
        }

        var scale = Math.Min(containerWidth / sourceWidth, containerHeight / sourceHeight);
        if (scale <= 0)
        {
            return false;
        }

        var renderedWidth = sourceWidth * scale;
        var renderedHeight = sourceHeight * scale;
        var offsetX = (containerWidth - renderedWidth) / 2;
        var offsetY = (containerHeight - renderedHeight) / 2;

        var relX = consolePoint.X - offsetX;
        var relY = consolePoint.Y - offsetY;

        if (!clampToImage && (relX < 0 || relY < 0 || relX >= renderedWidth || relY >= renderedHeight))
        {
            return false; // คลิกอยู่ในแถบ letterbox - ไม่ใช่ตำแหน่งใดบนภาพจริง (เฉพาะ MouseDown)
        }

        relX = Math.Clamp(relX, 0, renderedWidth - 1);
        relY = Math.Clamp(relY, 0, renderedHeight - 1);

        targetX = (ushort)Math.Clamp((int)Math.Round(relX / scale), 0, sourceWidth - 1);
        targetY = (ushort)Math.Clamp((int)Math.Round(relY / scale), 0, sourceHeight - 1);
        return true;
    }

    private static bool TryMapMouseButton(MouseButton wpfButton, out VncMouseButton vncButton)
    {
        switch (wpfButton)
        {
            case MouseButton.Left:
                vncButton = VncMouseButton.Left;
                return true;
            case MouseButton.Middle:
                vncButton = VncMouseButton.Middle;
                return true;
            case MouseButton.Right:
                vncButton = VncMouseButton.Right;
                return true;
            default:
                // XButton1/XButton2 (ปุ่มเสริม back/forward) - RFC 6143 §7.5.5 นิยาม button 1-5 ชัดเจน
                // (left/middle/right/wheel-up/wheel-down) เท่านั้น ไม่มีความหมายมาตรฐานสำหรับ bit 5-7 เลย
                // (แค่บอกว่า "button 1 to 8" มีที่ทางให้ใช้ได้ แต่ไม่ได้นิยามว่า target ตีความยังไง) - ไม่
                // implement ต่อเพราะจะเป็นการเดา ไม่ใช่ทำตาม spec ที่ verify แล้วจริง
                vncButton = default;
                return false;
        }
    }

    private void FullscreenImage_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        var handle = GetFullscreenHandle();
        if (handle is null)
        {
            return;
        }

        var now = DateTime.UtcNow;
        if (now - _fullscreenLastMouseMoveSentAt < FullscreenMouseMoveMinInterval)
        {
            return;
        }

        if (!TryMapFullscreenPointToTarget(e.GetPosition(FullscreenImage), handle, clampToImage: true, out var x, out var y))
        {
            return;
        }

        _fullscreenLastMouseMoveSentAt = now;
        _fullscreenLastMouseX = x;
        _fullscreenLastMouseY = y;
        _ = handle.SendMouseMoveAsync(x, y);
    }

    /// <summary>Mouse.Capture ไว้ตั้งแต่ MouseDown เพื่อให้ยังได้รับ MouseMove/MouseUp ต่อเนื่องแม้เมาส์ขยับออกนอกขอบเขต FullscreenImage ระหว่างลาก (drag) - ตรงกับพฤติกรรม drag ปกติของ Windows</summary>
    private void FullscreenImage_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        var handle = GetFullscreenHandle();
        if (handle is null)
        {
            return;
        }

        if (!TryMapMouseButton(e.ChangedButton, out var button))
        {
            return;
        }

        if (!TryMapFullscreenPointToTarget(e.GetPosition(FullscreenImage), handle, clampToImage: false, out var x, out var y))
        {
            return; // คลิกในแถบ letterbox - ไม่ส่งอะไรไป target เลย
        }

        Keyboard.Focus(LiveViewFullscreenOverlay); // Image ไม่ได้ถือ keyboard focus เอง (Focusable=false ปกติของ Image) - คืน focus ให้ overlay ที่รับ key event จริง เผื่อโดนคลิกแล้วหลุดไปจาก popup อื่นก่อนหน้า
        Mouse.Capture(FullscreenImage);
        e.Handled = true;

        _fullscreenMouseButtonDown = button;
        _fullscreenLastMouseX = x;
        _fullscreenLastMouseY = y;
        _ = handle.SendMouseButtonAsync(button, isDown: true, x, y);
    }

    private void FullscreenImage_PreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        var handle = GetFullscreenHandle();
        if (handle is null)
        {
            return;
        }

        if (!TryMapMouseButton(e.ChangedButton, out var button))
        {
            return;
        }

        // clampToImage=true เสมอตรงนี้ (ต่างจาก MouseDown) - ต้องปล่อยปุ่มให้สำเร็จเสมอไม่ว่าตำแหน่งปล่อย
        // จะอยู่ตรงไหน (แม้หลุดนอกภาพเล็กน้อยระหว่างลาก) ไม่งั้นปุ่มจะค้างเป็น stuck mouse-down บน target
        TryMapFullscreenPointToTarget(e.GetPosition(FullscreenImage), handle, clampToImage: true, out var x, out var y);

        Mouse.Capture(null);
        e.Handled = true;

        _fullscreenMouseButtonDown = null;
        _fullscreenLastMouseX = x;
        _fullscreenLastMouseY = y;
        _ = handle.SendMouseButtonAsync(button, isDown: false, x, y);
    }

    /// <summary>Scroll wheel - RFC 6143 §7.5.5 core spec เอง ไม่ใช่ extension (verify แล้ว - ดู comment ที่ VncMouseButton.WheelUp/WheelDown) ส่งเป็น click (กด+ปล่อยทันที) ซ้ำตามจำนวน notch ที่ขยับจริง ไม่ throttle (wheel ไม่ถี่เท่า MouseMove และการ drop notch จะทำให้ scroll ระยะไม่ตรง)</summary>
    private void FullscreenImage_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var handle = GetFullscreenHandle();
        if (handle is null)
        {
            return;
        }

        if (!TryMapFullscreenPointToTarget(e.GetPosition(FullscreenImage), handle, clampToImage: true, out var x, out var y))
        {
            return;
        }

        e.Handled = true;
        var notches = Math.Max(1, Math.Abs(e.Delta) / WheelDeltaPerNotch);
        var button = e.Delta > 0 ? VncMouseButton.WheelUp : VncMouseButton.WheelDown;

        _ = ForwardWheelNotchesAsync(handle, button, x, y, notches);
    }

    private static async Task ForwardWheelNotchesAsync(VncSessionHandle handle, VncMouseButton button, ushort x, ushort y, int notches)
    {
        for (var i = 0; i < notches; i++)
        {
            await handle.SendMouseClickAsync(button, x, y);
        }
    }

    /// <summary>
    /// popup/tooltip/element อื่นแย่ง keyboard focus ไประหว่างอยู่ใน fullscreen mode (เช่น ContextMenu ค้าง
    /// จาก SettingsMenuButton แวบมาโผล่พอดี) - ดึง focus กลับมาที่ overlay ทันทีที่มันหลุดไป ตราบใดที่ยัง
    /// อยู่ใน fullscreen mode จริง (เช็ค _liveViewFullscreenClientGuid ไม่ใช่แค่ IsVisible เพราะตอนกำลังจะ
    /// ปิด overlay เอง IsKeyboardFocusWithin ก็จะเปลี่ยนเป็น false ด้วยเหมือนกัน ต้องแยกให้ออกจากกรณีนั้น)
    /// </summary>
    private void LiveViewFullscreenOverlay_IsKeyboardFocusWithinChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_liveViewFullscreenClientGuid is null || LiveViewFullscreenOverlay.IsKeyboardFocusWithin)
        {
            return;
        }

        // บั๊กจริงที่ผู้ใช้เจอ (2026-09-10): หน้าต่างที่เปิดทับตอนอยู่เต็มจอ (เช่นหน้ารายงานผลการทำงาน)
        // "กดปิดไม่ได้" - เพราะเงื่อนไขเดิมดึง focus กลับมาที่ overlay ทุกครั้งที่ focus หลุด ไม่ว่าจะ
        // หลุดไปไหน พอหน้าต่างใหม่เปิดขึ้นมาและได้ focus บรรทัดนี้ก็ยึดกลับทันที หน้าต่างนั้นเลยใช้งาน
        // ไม่ได้เลย
        //
        // สิ่งที่ตั้งใจกันไว้แต่แรกคือ popup/ContextMenu **ภายในหน้าต่าง Dashboard เอง** ที่แวบมาแย่ง
        // focus ไม่ใช่หน้าต่างอื่นที่ผู้ใช้ตั้งใจเปิด - เช็ค IsActive จึงแยกสองกรณีนี้ออกจากกันได้ตรง ๆ
        // ถ้า Dashboard ไม่ได้เป็นหน้าต่างที่ active อยู่ แปลว่าผู้ใช้กำลังคุยกับหน้าต่างอื่น อย่าไปแย่ง
        //
        // UI-2 (2026-11-03): Dashboard เป็น UserControl ไม่ใช่ Window แล้ว เลยต้องถาม Window บรรพบุรุษ
        // (MainWindow) ว่า active อยู่ไหมแทนการเช็ค IsActive ของตัวเอง
        if (Window.GetWindow(this) is not { IsActive: true } activeWindow)
        {
            return;
        }

        // UI-12 (2026-11-05): ทดสอบบน Hyper-V - ปุ่มในแผง "คำสั่ง..." (SidePanelHost) และ dialog (DialogHost)
        // กดไม่ได้ตอนดูเต็มจอ เพราะทั้งสองอยู่ใน MainWindow "นอก" overlay นี้: คลิกปุ่มในแผง = focus ย้ายเข้าแผง ->
        // handler นี้ดึง focus กลับ overlay ทันที -> ButtonBase เสีย focus ระหว่างกดค้าง (ยกเลิกการกด) ปุ่มจึงไม่ทำงาน
        // และถ้าพิมพ์ในช่องของแผง ตัว key จะไหลเข้า overlay แล้วถูกส่งไปเครื่องนักเรียนด้วย (ForwardFullscreenKeyEvent)
        // => ถ้า focus ไปอยู่ในสองโฮสต์นี้ ห้ามดึงกลับ (keys ไม่ถูกส่งต่อเพราะ PreviewKeyDown ผูกที่ overlay เท่านั้น)
        // และรอให้ focus ออกจากโฮสต์ (แผง/dialog ปิด) แล้วค่อยคืน focus ให้ overlay
        if (activeWindow is MainWindow main)
        {
            static bool IsInside(DependencyObject? node, DependencyObject host)
            {
                while (node is not null)
                {
                    if (ReferenceEquals(node, host))
                    {
                        return true;
                    }

                    // popup (เช่น dropdown ของ ComboBox ในแผง) อยู่คนละ visual tree ต้องไต่ต่อผ่าน logical parent
                    node = (node is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(node) : null)
                        ?? LogicalTreeHelper.GetParent(node);
                }

                return false;
            }

            FrameworkElement[] hosts = [main.SidePanel, main.DialogHost];
            var focused = Keyboard.FocusedElement as DependencyObject;
            var host = hosts.FirstOrDefault(h => IsInside(focused, h));
            if (host is not null)
            {
                // คืน focus ให้ overlay หลัง focus ออกจากทั้งแผงและ dialog (ปิดแผง/dialog) - ถ้า focus แค่ย้ายจากโฮสต์หนึ่ง
                // ไปอีกโฮสต์ (เช่น เปิด dialog จากในแผง) ให้เปลี่ยนไปเฝ้าโฮสต์ใหม่แทน ไม่ดึงกลับ
                void Watch(FrameworkElement watched)
                {
                    DependencyPropertyChangedEventHandler? leave = null;
                    leave = (_, args) =>
                    {
                        if (args.NewValue is true)
                        {
                            return;
                        }

                        watched.IsKeyboardFocusWithinChanged -= leave;
                        Dispatcher.InvokeAsync(() =>
                        {
                            if (_liveViewFullscreenClientGuid is null
                                || LiveViewFullscreenOverlay.IsKeyboardFocusWithin
                                || !activeWindow.IsActive)
                            {
                                return; // ออกจาก fullscreen แล้ว / overlay ได้ focus เองแล้ว / ผู้ใช้ไปหน้าต่างอื่น
                            }

                            if (hosts.FirstOrDefault(h => h.IsKeyboardFocusWithin) is { } next)
                            {
                                Watch(next);
                                return;
                            }

                            Keyboard.Focus(LiveViewFullscreenOverlay);
                        }, DispatcherPriority.Input);
                    };
                    watched.IsKeyboardFocusWithinChanged += leave;
                }

                Watch(host);
                return;
            }
        }

        Dispatcher.InvokeAsync(() => Keyboard.Focus(LiveViewFullscreenOverlay), DispatcherPriority.Input);
    }

    private void LiveViewFullscreenOverlay_PreviewKeyDown(object sender, KeyEventArgs e) => ForwardFullscreenKeyEvent(e, isDown: true);
    private void LiveViewFullscreenOverlay_PreviewKeyUp(object sender, KeyEventArgs e) => ForwardFullscreenKeyEvent(e, isDown: false);

    /// <summary>
    /// e.Handled=true ตั้งไว้ก่อนเช็คอะไรทั้งหมด (แม้ handle จะเป็น null หรือ key ไม่มี mapping ก็ตาม) -
    /// สำคัญมาก: ต้องกัน WPF/Windows ประมวลผล key นี้เอง "ทุกกรณี" ไม่ใช่แค่กรณีที่ส่งสำเร็จ ไม่งั้น Tab จะ
    /// ขยับ focus ใน Console เอง, Escape อาจปิด dialog ผิดตัว ฯลฯ ระหว่างที่ตั้งใจจะพิมพ์/กดปุ่มบน target
    ///
    /// key == Key.System (WPF จัดกลุ่มนี้ให้ทุก key ที่กดพร้อม Alt ค้างอยู่ รวม Alt+F4 เอง) ต้องอ่านจาก
    /// e.SystemKey แทน e.Key ตรงๆ (ดู pattern เดียวกันใน VncPoolTestWindow.KeyTestBox_PreviewKey - Step 4g)
    ///
    /// **หมายเหตุสำคัญเรื่อง Alt+Tab/ปุ่ม Windows**: e.Handled=true ตรงนี้ป้องกันไม่ให้ WPF/Console เอง
    /// ประมวลผล key เหล่านี้ก็จริง แต่ "ไม่สามารถ" กัน Windows shell (Explorer) ไม่ให้แสดง task
    /// switcher/Start menu ของมันเองได้ - Alt+Tab/ปุ่ม Windows เป็น global hotkey ที่ shell ดักจับที่ระดับ
    /// ต่ำกว่า foreground application ใดๆ ทั้งสิ้น (คนละกลไกกับ routed keyboard event ของ WPF) ไม่มี
    /// WPF-level API ใดกันได้ ต้องใช้ SetWindowsHookEx(WH_KEYBOARD_LL) แบบ system-wide เท่านั้น - **ไม่ได้
    /// implement เพราะเป็นการยกระดับ scope ใหญ่มาก (แทรกแซงทั้งเครื่องครู ไม่ใช่แค่ apply กับ Console)
    /// ต้องถามยืนยันก่อนถ้าต้องการจริงๆ** ต่างจาก Alt+F4 ที่กันได้แน่นอนด้วยวิธีอื่นแล้ว (ดู Window.Closing
    /// ใน constructor) เพราะ Alt+F4 แค่ทำให้ "Console เองปิด" (แก้ที่ Window.Closing ได้ตรงจุด) แต่
    /// Alt+Tab/Windows key แค่ทำให้ "shell UI ของครูโผล่ขึ้นมาชั่วคราว" (ไม่มีผลเสียร้ายแรงเท่า - keysym ยัง
    /// ถูกส่งไป target ตามปกติเหมือนเดิมไม่ว่ากรณีไหน เพียงแต่โผล่ UI ฝั่งครูมาด้วยเฉยๆ)
    /// </summary>
    private void ForwardFullscreenKeyEvent(KeyEventArgs e, bool isDown)
    {
        e.Handled = true;

        // P2-C2: ดูอย่างเดียว (ปุ่ม "ควบคุม (VNC)" ปิดอยู่) Esc = ออกจากเต็มจอ · คีย์อื่นไม่ถูกส่งไปไหน ·
        // ควบคุมอยู่ทุกคีย์รวม Esc ไปเครื่องนักเรียน (ออกด้วยปุ่ม "ออกจากเต็มจอ")
        if (!_fullscreenControlEnabled)
        {
            if (isDown && e.Key == Key.Escape && _liveViewFullscreenClientGuid is not null)
            {
                BackToGridButton_Click(this, new RoutedEventArgs());
            }

            return;
        }

        var handle = GetFullscreenHandle();
        if (handle is null)
        {
            return;
        }

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var vkCode = KeyInterop.VirtualKeyFromKey(key);

        try
        {
            _ = handle.SendKeyPressAsync(vkCode, isDown);
            FullscreenStatusText.Text = "";
        }
        catch (NotSupportedException ex)
        {
            FullscreenStatusText.Text = ex.Message;
        }
    }

    private void NewUserUsernameBox_TextChanged(object sender, TextChangedEventArgs e)
    {

    }

    /// <summary>API ที่คืน (success, message) - ข้อความมาจาก Server เอง ใช้ตรง ๆ แยกแค่ชนิดของ toast</summary>
    private static void ShowResultToast(bool success, string message)
    {
        if (success)
        {
            ToastService.Success(message);
        }
        else
        {
            ToastService.Error(message);
        }
    }

    /// <summary>
    /// ผู้ใช้สลับเวลาไทย/UTC ในหน้าตั้งค่า - หัวคอลัมน์เปลี่ยนเองแล้ว (Controls.TimeColumn) ตรงนี้
    /// สั่งให้เซลล์ที่แปลงด้วย DisplayTimeConverter ประเมินค่าใหม่ และวาดแผงข้อมูลเครื่องใหม่
    /// </summary>
    private void OnTimeDisplayModeChanged()
    {
        ClientsGrid.Items.Refresh();
        LogsGrid.Items.Refresh();
        AuditLogGrid.Items.Refresh();
        UsersGrid.Items.Refresh();
        UpdateClientInspector();
    }
}
