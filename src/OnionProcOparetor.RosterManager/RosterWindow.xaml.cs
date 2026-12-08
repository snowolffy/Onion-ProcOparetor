using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using OnionProcOparetor.RosterManager.Models;
using OnionProcOparetor.RosterManager.Services;
using OnionProcOparetor.UI.Controls;
using OnionProcOparetor.UI.Services;

namespace OnionProcOparetor.RosterManager;

/// <summary>
/// หน้าหลัก Roster Manager v2 (P2-R2a) - ส่วนนี้คือ "เปลือก": โหลดรายชื่อครั้งเดียวทั้งโรงเรียนแล้วกรอง/นับฝั่ง client
/// (จำนวนในแถบซ้าย ชิป และหัวตาราง จึงมาจากรายการเดียวกันเสมอ) · การกระทำ (รีเซ็ต/ปลดล็อก/ย้าย/ปิดใช้งาน) อยู่ใน
/// RosterWindow.Actions.cs · ปุ่ม "ออกใบรหัสใหม่" อยู่ใน RosterWindow.Reissue.cs (P2-R2b เขียนทับ)
///
/// บั๊กเดิมที่แก้: ตัวเลข "ทั้งหมด" ในแถบซ้าย (34) ไม่ตรงหัวตาราง (36) เพราะแถบซ้ายใช้ GET /api/students/promote/preview
/// ซึ่งนับเฉพาะ !IsDisabled (ตั้งใจไว้สำหรับหน้าเลื่อนชั้น) ขณะที่ตารางโหลด /api/students ที่รวมคนปิดใช้งานด้วย
/// ตอนนี้นับจากรายการที่โหลดมาเอง จึงตรงกันเสมอ
/// </summary>
public partial class RosterWindow : Window
{
    private readonly ApiClient _api;
    private readonly DispatcherTimer _searchDebounce;
    private readonly SplitPane _split;
    private Task _initialLoad = Task.CompletedTask;

    /// <summary>ทุกคนที่โหลดมาจาก Server (รวมปิดใช้งาน) - ไม่ผ่านตัวกรอง</summary>
    private List<StudentDto> _allStudents = new();

    /// <summary>แถวที่แสดงในตารางตอนนี้ (หลังกรองห้อง/มุมมอง/ชิป/ค้นหา)</summary>
    private List<StudentDto> _visibleStudents = new();

    /// <summary>มุมมองที่เลือกในแถบซ้าย: all | room | locked | mustchange | disabled</summary>
    private string _viewKey = "all";

    /// <summary>ห้องที่เลือก (เฉพาะ _viewKey == "room") - null = ไม่ได้กรองห้อง</summary>
    private string? _className;

    /// <summary>ชิปสถานะที่เลือก: "" = ทั้งหมด | normal | locked | mustchange | disabled</summary>
    private string _chipKey = "";

    private bool _building;
    private bool _suppressSelection;
    private bool _panelShown;
    private double _panelRatio = 2.0;
    private bool _loadFailed;
    private int _panelStudentId;

    /// <summary>ชุดรหัสผ่านที่เพิ่งสร้าง/รีเซ็ตล่าสุด (เก็บใน memory ของ session นี้เท่านั้น ไม่ลงดิสก์ - รหัสแสดงได้
    /// ครั้งเดียวตาม docs/roadmap.md "เก็บแบบ hash ย้อนดูไม่ได้")</summary>
    private List<PasswordSlipDto> _lastPrintableSlips = new();

    // ---- สำหรับ partial class อื่น (RosterWindow.Reissue.cs ของ P2-R2b) ----
    /// <summary>ห้องที่เลือกอยู่ (null = ไม่ได้เลือกห้อง เช่น "ทั้งหมด" หรือมุมมองต้องดูแล)</summary>
    private string? CurrentClassName => _viewKey == "room" ? _className : null;
    /// <summary>มุมมอง: all | room | locked | mustchange | disabled</summary>
    private string CurrentViewKey => _viewKey;
    /// <summary>ชิปสถานะ: "" | normal | locked | mustchange | disabled</summary>
    private string CurrentStatusChip => _chipKey;
    /// <summary>นักเรียนที่ติ๊ก/เลือกอยู่ในตารางตอนนี้</summary>
    private List<StudentDto> SelectedStudents => StudentsGrid.SelectedItems.Cast<StudentDto>().ToList();
    /// <summary>ทุกคนที่โหลดมา (ไม่ผ่านตัวกรอง)</summary>
    private IReadOnlyList<StudentDto> AllLoadedStudents => _allStudents;
    /// <summary>แถวที่เห็นในตารางตอนนี้ (ผ่านตัวกรองห้อง/สถานะ/ค้นหาแล้ว)</summary>
    private IReadOnlyList<StudentDto> VisibleStudents => _visibleStudents;

    private sealed class SideItem
    {
        public string Label { get; init; } = "";
        public bool IsHeader { get; init; }
        public int Count { get; init; }
        public string Badge { get; init; } = "";
        public Thickness Pad { get; init; }
        public string View { get; init; } = "all";
        public string? ClassName { get; init; }
    }

    public RosterWindow(ApiClient api)
    {
        InitializeComponent();
        _api = api;

        _searchDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _searchDebounce.Tick += (_, _) => { _searchDebounce.Stop(); ApplyFilter(keepSelection: false); };

        SessionUserText.Text = $"{_api.DisplayName} ({_api.Role})";
        SessionServerText.Text = (_api.BaseUrl ?? "").Replace("http://", "").Replace("https://", "");

        // Teacher แก้กฎถาวร/ผู้ใช้/ห้องไม่ได้ - Server ตอบ 403 อยู่แล้ว นี่แค่ UX
        ImportButton.IsEnabled = _api.IsAdmin;
        AddButton.IsEnabled = _api.IsAdmin;
        EmptyImportButton.IsEnabled = _api.IsAdmin;
        EmptyAddButton.IsEnabled = _api.IsAdmin;
        PromoteMenuItem.IsEnabled = _api.IsAdmin;

        // SplitPane (ตัวกลางร่วมกับ Console): ตาราง | แผงขวา · ซ่อนแผงด้วยการยุบคอลัมน์ ไม่สร้าง visual tree ใหม่
        // (ไม่งั้นตารางเสียโฟกัสคีย์บอร์ดทุกครั้งที่เลือก/เลิกเลือก)
        _split = new SplitPane { MinFirst = 420, MinSecond = 300, FirstLength = new GridLength(_panelRatio, GridUnitType.Star) };
        BodyHost.Children.Remove(TableCard);
        Parking.Children.Remove(SidePanelCard);
        _split.First = TableCard;
        _split.Second = SidePanelCard;
        BodyHost.Children.Add(_split);
        SetPanelShown(false, force: true);

        UpdateThemeButton();
        ThemeService.ThemeChanged += UpdateThemeButton;

        _initialLoad = ReloadAsync();
    }

    // ==================== โหลดข้อมูล ====================

    private async Task ReloadAsync()
    {
        try
        {
            _allStudents = await _api.GetStudentsAsync();
            _loadFailed = false;
            ClearBanner();
        }
        catch (Exception ex)
        {
            _loadFailed = true;
            ShowBanner($"โหลดรายชื่อนักเรียนไม่สำเร็จ: {ex.Message}");
        }

        BuildSidebar();
        ApplyFilter(keepSelection: true);
    }

    // ==================== แถบซ้าย ====================

    private void BuildSidebar()
    {
        var all = _allStudents;
        var items = new List<SideItem>
        {
            new() { Label = "ต้องดูแล", IsHeader = true },
            new() { Label = "ถูกล็อก", View = "locked", Count = all.Count(s => s.StatusKey == "locked"),
                    Badge = all.Any(s => s.StatusKey == "locked") ? "Red" : "", Pad = new Thickness(0) },
            new() { Label = "ยังไม่เปลี่ยนรหัส", View = "mustchange", Count = all.Count(s => s.StatusKey == "mustchange"),
                    Badge = all.Any(s => s.StatusKey == "mustchange") ? "Amber" : "", Pad = new Thickness(0) },
            new() { Label = "ปิดใช้งาน", View = "disabled", Count = all.Count(s => s.StatusKey == "disabled"), Pad = new Thickness(0) },
            new() { Label = "ห้องเรียน", IsHeader = true },
            // นับทุกคนที่โหลดมา (รวมปิดใช้งาน) = ตรงกับหัวตารางตอนเลือก "ทั้งหมด"
            new() { Label = "ทั้งหมด", View = "all", Count = all.Count, Pad = new Thickness(0) },
        };

        string? lastGrade = null;
        foreach (var className in all.Select(s => s.ClassName).Distinct().OrderBy(c => c, Natural.Comparer))
        {
            var slash = className.IndexOf('/');
            var grade = slash > 0 ? className[..slash] : null;
            if (grade is not null && grade != lastGrade)
            {
                items.Add(new SideItem { Label = grade, IsHeader = true });
            }
            lastGrade = grade;
            items.Add(new SideItem
            {
                Label = className, View = "room", ClassName = className,
                Count = all.Count(s => s.ClassName == className),
                Pad = new Thickness(grade is null ? 0 : 12, 0, 0, 0)
            });
        }

        _building = true;
        SideList.ItemsSource = items;
        var current = items.FirstOrDefault(i => !i.IsHeader && i.View == _viewKey && i.ClassName == _className);
        if (current is null)
        {
            _viewKey = "all";
            _className = null;
            current = items.First(i => !i.IsHeader && i.View == "all");
        }
        SideList.SelectedItem = current;
        _building = false;
    }

    private void SideList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_building || SideList.SelectedItem is not SideItem item) return;

        _viewKey = item.View;
        _className = item.ClassName;
        _chipKey = "";
        ApplyFilter(keepSelection: false);
    }

    // ==================== กรอง + วาดตาราง ====================

    private bool IsAttentionView => _viewKey is "locked" or "mustchange" or "disabled";

    private void ApplyFilter(bool keepSelection)
    {
        var keepIds = keepSelection ? SelectedStudents.Select(s => s.Id).ToHashSet() : new HashSet<int>();

        IEnumerable<StudentDto> scope = _viewKey switch
        {
            "room" => _allStudents.Where(s => s.ClassName == _className),
            "locked" or "mustchange" or "disabled" => _allStudents.Where(s => s.StatusKey == _viewKey),
            _ => _allStudents
        };
        var scopeList = scope.ToList();

        RebuildChips(scopeList);

        IEnumerable<StudentDto> rows = scopeList;
        if (!IsAttentionView && _chipKey.Length > 0)
        {
            rows = rows.Where(s => s.StatusKey == _chipKey);
        }

        var search = SearchBox.Text.Trim();
        if (search.Length > 0)
        {
            rows = rows.Where(s =>
                s.FullName.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                s.StudentCode.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                (s.SchoolEmail?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        _visibleStudents = rows.OrderBy(s => s.ClassName, Natural.Comparer).ThenBy(s => s.StudentCode, Natural.Comparer).ToList();

        _suppressSelection = true;
        StudentsGrid.ItemsSource = _visibleStudents;
        StudentsGrid.SelectedItems.Clear();
        foreach (var s in _visibleStudents.Where(s => keepIds.Contains(s.Id)))
        {
            StudentsGrid.SelectedItems.Add(s);
        }
        _suppressSelection = false;

        RenderChrome();
        OnSelectionChanged();
    }

    private void RebuildChips(List<StudentDto> scope)
    {
        ChipPanel.Children.Clear();
        if (IsAttentionView) return;

        void Add(string key, string label, int count)
        {
            var text = new TextBlock();
            text.Inlines.Add(new System.Windows.Documents.Run(label + " "));
            text.Inlines.Add(new System.Windows.Documents.Run(count.ToString()) { FontWeight = FontWeights.Bold });
            var chip = new RadioButton
            {
                Content = text, Tag = key, GroupName = "chips", IsChecked = _chipKey == key,
                Style = (Style)FindResource("ChipStyle")
            };
            chip.Click += (_, _) => { _chipKey = key; ApplyFilter(keepSelection: false); };
            ChipPanel.Children.Add(chip);
        }

        Add("", "ทั้งหมด", scope.Count);
        Add("normal", "ปกติ", scope.Count(s => s.StatusKey == "normal"));
        Add("locked", "ถูกล็อก", scope.Count(s => s.StatusKey == "locked"));
        Add("mustchange", "ยังไม่เปลี่ยนรหัส", scope.Count(s => s.StatusKey == "mustchange"));
        Add("disabled", "ปิดใช้งาน", scope.Count(s => s.StatusKey == "disabled"));
    }

    private string ViewLabel => _viewKey switch
    {
        "room" => _className ?? "",
        "locked" => "ถูกล็อก",
        "mustchange" => "ยังไม่เปลี่ยนรหัส",
        "disabled" => "ปิดใช้งาน",
        _ => "ทั้งหมด"
    };

    /// <summary>วาดส่วนที่ขึ้นกับมุมมอง: หัวเรื่อง ปุ่ม คอลัมน์ ท้ายตาราง และหน้าว่าง</summary>
    private void RenderChrome()
    {
        var empty = _allStudents.Count == 0 && !_loadFailed;
        EmptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;

        HeaderTitleRun.Text = ViewLabel;
        HeaderCountRun.Text = IsAttentionView
            ? $"  {_visibleStudents.Count} คน · ทุกห้อง"
            : $"  {_visibleStudents.Count} คน";

        NormalToolbar.Visibility = IsAttentionView ? Visibility.Collapsed : Visibility.Visible;
        AttentionToolbar.Visibility = IsAttentionView && _viewKey != "disabled" ? Visibility.Visible : Visibility.Collapsed;
        if (_viewKey == "locked")
        {
            AttentionPrimaryButton.Content = $"ปลดล็อกทั้งหมด ({_visibleStudents.Count})";
            AttentionPrimaryButton.IsEnabled = _visibleStudents.Count > 0;
        }
        else if (_viewKey == "mustchange")
        {
            AttentionPrimaryButton.Content = $"ออกใบรหัสใหม่ ({_visibleStudents.Count} คน)";
            AttentionPrimaryButton.IsEnabled = _visibleStudents.Count > 0;
        }

        RoomColumn.Visibility = _viewKey == "room" ? Visibility.Collapsed : Visibility.Visible;
        CauseColumn.Visibility = IsAttentionView ? Visibility.Visible : Visibility.Collapsed;

        FooterText.Text = $"{_visibleStudents.Count} คน · {ViewLabel}";
        NoResultText.Visibility = _visibleStudents.Count == 0 && _allStudents.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _searchDebounce.Stop();
        _searchDebounce.Start();
    }

    // ==================== การเลือก ====================

    private void StudentsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelection) return;
        OnSelectionChanged();
    }

    private void OnSelectionChanged()
    {
        var selected = SelectedStudents;
        var count = selected.Count;

        // ช่องติ๊กหัวตาราง: ครบ = ติ๊ก · บางส่วน = ขีดกลาง · ไม่มี = ว่าง
        HeaderCheck.IsChecked = count == 0 ? false : count == _visibleStudents.Count ? true : null;

        var multi = count > 1;
        BulkBar.Visibility = multi ? Visibility.Visible : Visibility.Collapsed;
        FilterRow.Visibility = multi ? Visibility.Hidden : Visibility.Visible;
        if (multi)
        {
            BulkCountText.Text = $"เลือกแล้ว {count} คน";
            BulkUnlockButton.IsEnabled = selected.Any(s => s.IsLocked && !s.IsDisabled);
            BulkMoveButton.IsEnabled = _api.IsAdmin;
            BulkDisableButton.IsEnabled = _api.IsAdmin;
        }

        if (count == 1) RenderPanel(selected[0]);

        // เปิด/ปิดแผงขวาทำให้ตารางเปลี่ยนความกว้าง (ปุ่มลัดท้ายแถวขยับ) - ถ้าการเลือกมาจากการกดเมาส์ที่ปุ่มลัดเอง
        // ต้องรอปล่อยเมาส์ก่อน ไม่งั้นปุ่มหนีไปจากใต้เมาส์ก่อนคลิกเสร็จ (บั๊กที่เจอตอนทดสอบด้วยเมาส์จริง)
        if (Mouse.LeftButton == MouseButtonState.Pressed)
        {
            if (!_panelWaitingForMouseUp)
            {
                _panelWaitingForMouseUp = true;
                AddHandler(PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler(OnMouseUpApplyPanel), true);
            }
            return;
        }

        ApplyPanelVisibility();
    }

    private bool _panelWaitingForMouseUp;

    private void OnMouseUpApplyPanel(object sender, MouseButtonEventArgs e)
    {
        RemoveHandler(PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler(OnMouseUpApplyPanel));
        _panelWaitingForMouseUp = false;
        // หลังเหตุการณ์คลิกของปุ่มทำงานเสร็จ (Click ยิงตอนปล่อย) ค่อยจัด layout
        Dispatcher.BeginInvoke(ApplyPanelVisibility, DispatcherPriority.Background);
    }

    private void ApplyPanelVisibility()
    {
        var selected = SelectedStudents;
        if (selected.Count == 1) RenderPanel(selected[0]);
        SetPanelShown(selected.Count == 1);
    }

    private void RowCheck_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        // สลับการเลือกของแถวนั้นเฉยๆ (เพิ่ม/เอาออก) ไม่ล้างแถวอื่น แล้วกันไม่ให้ DataGrid เลือกแถวเดี่ยวทับ
        for (var d = sender as DependencyObject; d is not null; d = System.Windows.Media.VisualTreeHelper.GetParent(d))
        {
            if (d is DataGridRow row)
            {
                row.IsSelected = !row.IsSelected;
                break;
            }
        }
        e.Handled = true;
    }

    private void HeaderCheck_Click(object sender, RoutedEventArgs e)
    {
        // คลิกแล้ว IsChecked ถูกวนค่าไปแล้ว - ตัดสินใจจากจำนวนที่เลือกจริง: ยังไม่ครบ = เลือกทั้งหมด · ครบแล้ว = ล้าง
        var selectAll = StudentsGrid.SelectedItems.Count < _visibleStudents.Count;
        if (selectAll) StudentsGrid.SelectAll();
        else StudentsGrid.UnselectAll();
    }

    private void BulkClearButton_Click(object sender, RoutedEventArgs e) => StudentsGrid.UnselectAll();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && StudentsGrid.SelectedItems.Count > 0 && Keyboard.FocusedElement is not TextBox)
        {
            StudentsGrid.UnselectAll();
            e.Handled = true;
        }
    }

    // ==================== แผงขวา ====================

    private void SetPanelShown(bool show, bool force = false)
    {
        if (show == _panelShown && !force) return;
        _panelShown = show;

        var splitter = _split.Children.OfType<GridSplitter>().First();
        var cols = _split.ColumnDefinitions;
        if (show)
        {
            cols[0].Width = new GridLength(_panelRatio, GridUnitType.Star);
            cols[2].MinWidth = _split.MinSecond;
            cols[2].Width = new GridLength(1, GridUnitType.Star);
            splitter.Visibility = Visibility.Visible;
            SidePanelCard.Visibility = Visibility.Visible;
        }
        else
        {
            // จำสัดส่วนที่ผู้ใช้ลากไว้ แล้วยุบคอลัมน์ขวา (ตารางได้ที่เต็ม)
            if (cols[0].Width.IsStar && cols[2].Width.IsStar && cols[2].Width.Value > 0)
            {
                _panelRatio = Math.Clamp(cols[0].Width.Value / cols[2].Width.Value, 0.8, 6);
            }
            splitter.Visibility = Visibility.Collapsed;
            SidePanelCard.Visibility = Visibility.Collapsed;
            cols[2].MinWidth = 0;
            cols[2].Width = new GridLength(0);
            cols[0].Width = new GridLength(1, GridUnitType.Star);
        }
    }

    private void PanelCloseButton_Click(object sender, RoutedEventArgs e) => StudentsGrid.UnselectAll();

    private void RenderPanel(StudentDto student)
    {
        _panelStudentId = student.Id;
        PanelCrumb.Text = $"{student.StudentCode} · {student.ClassName}";
        PanelName.Text = student.FullName;
        PanelStatusBadge.Content = student.StatusLabel;
        PanelStatusBadge.Tag = student.BadgeTag;

        PanelCode.Text = student.StudentCode;
        PanelRoom.Text = student.ClassName;
        PanelEmail.Text = string.IsNullOrEmpty(student.SchoolEmail) ? "-" : student.SchoolEmail;
        PanelCreated.Text = ThaiDate(student.CreatedAt);

        var locked = student.IsLocked && !student.IsDisabled;
        LockBox.Visibility = locked ? Visibility.Visible : Visibility.Collapsed;
        if (locked)
        {
            LockTitle.Text = $"ถูกล็อก · กรอกรหัสผิด {student.FailedLoginCount} ครั้ง";
            LockDetail.Text = $"ล็อกเมื่อประมาณ {StudentDto.FormatRelative(student.UpdatedAt)}";
            PanelUnlockButton.IsEnabled = true;
        }

        PanelResetButton.IsEnabled = true;
        PanelEditButton.Visibility = _api.IsAdmin ? Visibility.Visible : Visibility.Collapsed;
        PanelMoveButton.Visibility = _api.IsAdmin ? Visibility.Visible : Visibility.Collapsed;
        PanelDisableButton.Content = student.IsDisabled ? "เปิดใช้งานบัญชี" : "ปิดใช้งานบัญชี";
        PanelDisableButton.SetResourceReference(StyleProperty, student.IsDisabled ? "ButtonSecondary" : "ButtonDanger");
        PanelDisableButton.Visibility = _api.IsAdmin ? Visibility.Visible : Visibility.Collapsed;

        _ = LoadPanelHistoryAsync(student);
    }

    private async Task LoadPanelHistoryAsync(StudentDto student)
    {
        PanelHistoryList.Children.Clear();
        List<SessionHistoryRowDto> history;
        try
        {
            history = await _api.GetSessionHistoryAsync(student.StudentCode, take: 4);
        }
        catch
        {
            return;
        }

        if (_panelStudentId != student.Id) return; // เลือกคนอื่นไปแล้ว

        // P2-F2: โหลดประวัติอาจถูกเรียกซ้อนสองรอบ (selection เปลี่ยนสองครั้ง) - ทั้งสองรอบล้างรายการก่อน await แล้วต่างต่อท้าย
        // ทำให้ข้อความ "ยังไม่มีประวัติ" ซ้ำสองบรรทัด จึงล้างอีกครั้งตรงนี้หลัง await (รอบที่มาทีหลังเป็นฝ่ายชนะ)
        PanelHistoryList.Children.Clear();

        if (history.Count == 0)
        {
            PanelHistoryList.Children.Add(new TextBlock
            {
                Text = "ยังไม่มีประวัติการใช้เครื่อง", FontSize = 12, Foreground = (System.Windows.Media.Brush)FindResource("Brush.Text.Secondary")
            });
            return;
        }

        // ล็อกอินครั้งล่าสุด -> บอกเครื่องในกล่องแดงด้วย (Server ไม่เก็บเครื่องที่ถูกล็อกโดยตรง)
        if (student.IsLocked && !student.IsDisabled)
        {
            LockDetail.Text = $"ล็อกเมื่อประมาณ {StudentDto.FormatRelative(student.UpdatedAt)} · เครื่องที่ใช้ล่าสุด {history[0].MachineName}";
        }

        foreach (var row in history)
        {
            AddHistoryLine($"ล็อกอิน {row.MachineName}", StudentDto.FormatRelative(row.StartedAt));
            if (row.EndedAt is { } ended) AddHistoryLine("ออกจากระบบ", StudentDto.FormatRelative(ended), dim: true);
        }
    }

    private void AddHistoryLine(string left, string right, bool dim = false)
    {
        var secondary = (System.Windows.Media.Brush)FindResource("Brush.Text.Secondary");
        var line = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
        var time = new TextBlock { Text = right, FontSize = 12, Foreground = secondary, Margin = new Thickness(8, 0, 0, 0) };
        DockPanel.SetDock(time, Dock.Right);
        line.Children.Add(time);
        line.Children.Add(new TextBlock
        {
            Text = left, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = dim ? secondary : (System.Windows.Media.Brush)FindResource("Brush.Text.Primary"),
            Margin = new Thickness(dim ? 14 : 0, 0, 0, 0)
        });
        PanelHistoryList.Children.Add(line);
    }

    private static readonly string[] ThaiMonthsLong = { "ม.ค.", "ก.พ.", "มี.ค.", "เม.ย.", "พ.ค.", "มิ.ย.", "ก.ค.", "ส.ค.", "ก.ย.", "ต.ค.", "พ.ย.", "ธ.ค." };

    private static string ThaiDate(DateTime utc)
    {
        var local = DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime();
        return $"{local.Day} {ThaiMonthsLong[local.Month - 1]} {local.Year + 543}";
    }

    // ==================== ธีม / ออกจากระบบ ====================

    private void UpdateThemeButton()
    {
        var dark = ThemeService.IsDarkActive;
        ThemeToggleButton.Content = dark ? "ธีมสว่าง" : "ธีมมืด";
        ThemeToggleButton.Tag = dark ? "sun" : "moon";
    }

    private void ThemeToggleButton_Click(object sender, RoutedEventArgs e) => ThemeService.Toggle();

    private void LogoutButton_Click(object sender, RoutedEventArgs e)
    {
        var login = new LoginWindow();
        login.Show();
        Close();
    }

    // ==================== แถบประกาศ ====================

    private void ShowBanner(string message)
    {
        BannerText.Text = message;
        BannerBorder.Visibility = Visibility.Visible;
    }

    private void ClearBanner() => BannerBorder.Visibility = Visibility.Collapsed;

    private async void BannerFixButton_Click(object sender, RoutedEventArgs e) => await ReloadAsync();

    private void RosterWindow_Closed(object sender, EventArgs e)
    {
        ThemeService.ThemeChanged -= UpdateThemeButton;
        RosterDiagnostics.WriteLine("RosterWindow ปิด");
    }

#if DEBUG
    /// <summary>เครื่องมือจับภาพตรวจ UI เท่านั้น: ตั้งมุมมอง/ห้อง/แถวที่เลือก (รหัสนักเรียนคั่น ,) หรือจำลองว่าไม่มีนักเรียน</summary>
    internal async Task DebugApplyAsync(string? view, string? className, string? selectCodes, bool empty)
    {
        await _initialLoad;
        if (empty)
        {
            _allStudents = new List<StudentDto>();
        }

        _viewKey = view ?? (className is null ? "all" : "room");
        _className = className;
        BuildSidebar();
        ApplyFilter(keepSelection: false);

        if (!string.IsNullOrEmpty(selectCodes))
        {
            var codes = selectCodes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet();
            foreach (var s in _visibleStudents.Where(s => codes.Contains(s.StudentCode)))
            {
                StudentsGrid.SelectedItems.Add(s);
            }
        }
    }
#endif
}

/// <summary>เรียงแบบธรรมชาติ: "ม.1/2" ก่อน "ม.1/10" (ตัวเลขเทียบเป็นเลข ไม่ใช่ตัวอักษร)</summary>
internal sealed class Natural : IComparer<string>
{
    public static readonly Natural Comparer = new();

    public int Compare(string? x, string? y)
    {
        x ??= ""; y ??= "";
        int i = 0, j = 0;
        while (i < x.Length && j < y.Length)
        {
            if (char.IsDigit(x[i]) && char.IsDigit(y[j]))
            {
                int si = i, sj = j;
                while (i < x.Length && char.IsDigit(x[i])) i++;
                while (j < y.Length && char.IsDigit(y[j])) j++;
                var a = x[si..i].TrimStart('0');
                var b = y[sj..j].TrimStart('0');
                if (a.Length != b.Length) return a.Length.CompareTo(b.Length);
                var c = string.CompareOrdinal(a, b);
                if (c != 0) return c;
            }
            else
            {
                var c = x[i].CompareTo(y[j]);
                if (c != 0) return c;
                i++; j++;
            }
        }
        return (x.Length - i).CompareTo(y.Length - j);
    }
}
