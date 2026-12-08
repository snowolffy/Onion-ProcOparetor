using System.Windows;
using System.Windows.Controls;
using OnionProcOparetor.Console.Models;
using OnionProcOparetor.Console.Services;

namespace OnionProcOparetor.Console;

/// <summary>
/// หน้า "โมดูล" (M0-3, 2026-11-10) - Admin เท่านั้น (เมนูถูกซ่อนจากบทบาทอื่น และ Server ตอบ 403 อยู่แล้ว)
/// ทำ 3 อย่าง: สวิตช์เปิด/ปิดโมดูล (ยืนยันก่อนปิดทุกครั้งพร้อมบอกผลที่เครื่องนักเรียน) · แสดงโปรแกรมเสริม
/// จาก MSI (อ่านอย่างเดียว) · ลบข้อมูลของโมดูลที่ปิดอยู่ (สำรองทั้งชุดก่อน + พิมพ์ชื่อยืนยัน - ฝั่ง Server)
/// </summary>
public partial class ModulesPage : UserControl
{
    private ApiClient? _apiClient;
    private List<ModuleDetailDto> _modules = new();
    private bool _loading;

    /// <summary>สวิตช์เปลี่ยนสำเร็จ - ให้ DashboardWindow ถามรายการโมดูลใหม่แล้วคำนวณเมนูทันที</summary>
    public event Action? ModulesChanged;

    /// <summary>ข้อความอธิบายของแต่ละโมดูล (Server ส่งมาแค่ key/ชื่อ/ไฟล์/ขนาด จึงเก็บคำอธิบายไว้ฝั่งนี้)</summary>
    private sealed record ModuleInfo(string Description, string? Dependency, string[] OffEffects);

    private static readonly Dictionary<string, ModuleInfo> Infos = new(StringComparer.OrdinalIgnoreCase)
    {
        ["website"] = new(
            "กฎเว็บ, แหล่งรายการเว็บ, hardening เบราว์เซอร์, ชุด Allow-list, ประวัติเว็บ, โหมดสอบ (allow-list)",
            "ปิดแล้ว: ชุดสอบที่อนุญาตบางเว็บจะบล็อกทุกเว็บแทน (เมื่อระบบสอบใหม่ M1 มา)",
            new[]
            {
                "ภายใน ~30 วิ เครื่องนักเรียนจะ<b>ล้าง policy เว็บทั้งหมด</b> (กฎเว็บ, hardening เบราว์เซอร์) และหยุดส่งประวัติเว็บ",
                "เมนู \"เว็บ\" หายจาก Console และมือถือของทุกคน",
                "ข้อมูลกฎและประวัติยังเก็บไว้ เปิดกลับแล้วใช้ได้เหมือนเดิม"
            }),
        ["signin"] = new(
            "บัญชีนักเรียน, จอล็อกอิน, ประวัติการใช้เครื่อง · ตั้งบังคับล็อกอินได้ที่ ตั้งค่า › Sign-in",
            "ปิดแล้ว: ไม่มีจอล็อกอินที่เครื่องนักเรียน · ระบบสอบเหลือแค่แบบ Guest",
            new[]
            {
                "ภายใน ~30 วิ เครื่องนักเรียนจะ<b>ไม่ขึ้นจอล็อกอินอีก</b> ใช้เครื่องได้เลยโดยไม่ต้องล็อกอิน",
                "เมนู \"นักเรียน\" และการ์ด \"นักเรียนที่ล็อกอิน\" หายจาก Console และมือถือของทุกคน",
                "ข้อมูลนักเรียนและประวัติยังเก็บไว้ เปิดกลับแล้วใช้ได้เหมือนเดิม"
            }),
        ["exam"] = new(
            "รอบสอบ, ชุดสอบ/คลังโจทย์, ตรวจและประกาศคะแนน, หน้าจอสอบที่เครื่องนักเรียน (Exam Shell)",
            null,
            new[]
            {
                "ครูเริ่มรอบสอบใหม่ไม่ได้ · เครื่องนักเรียนไม่เข้าโหมดสอบ",
                "เมนูสอบหายจาก Console และมือถือของทุกคน",
                "ชุดสอบ โจทย์ และผลสอบที่มีอยู่ยังเก็บไว้ เปิดกลับแล้วใช้ได้เหมือนเดิม"
            }),
        ["teaching"] = new(
            "เปิด URL/โปรแกรมทั้งห้อง, ยกมือ, แจก/เก็บไฟล์",
            "ปิดแล้ว: ระบบสอบไม่เก็บไฟล์อัตโนมัติตอนหมดเวลา (เมื่อระบบสอบใหม่ M1 มา)",
            new[]
            {
                "นักเรียนยกมือไม่ได้ · ครูเปิด URL/โปรแกรมทั้งห้อง และแจก/เก็บไฟล์ไม่ได้",
                "เมนู \"เครื่องมือสอน\" และคิวยกมือบนหน้าแรกหายจาก Console และมือถือของทุกคน",
                "ข้อมูลที่ตั้งไว้ (รายการโปรแกรมที่เปิดได้ ฯลฯ) ยังเก็บไว้ เปิดกลับแล้วใช้ได้เหมือนเดิม"
            }),
    };

    public ModulesPage()
    {
        InitializeComponent();
        IsVisibleChanged += async (_, e) =>
        {
            if (e.NewValue is true)
            {
                await LoadAsync();
            }
        };
    }

    public void Initialize(ApiClient apiClient) => _apiClient = apiClient;

    private async Task LoadAsync()
    {
        if (_apiClient is null || _loading)
        {
            return;
        }

#if DEBUG
        if (PreviewSampleData)
        {
            _modules = PreviewModules();
            BuildRows();
            return;
        }
#endif

        _loading = true;
        try
        {
            var details = await _apiClient.GetModuleDetailsAsync();
            if (details is null)
            {
                LoadErrorText.Text = "โหลดรายการโมดูลไม่สำเร็จ (ต้องเป็น Admin และต่อ Server อยู่)";
                LoadErrorText.Visibility = Visibility.Visible;
                return;
            }

            LoadErrorText.Visibility = Visibility.Collapsed;
            _modules = details;
            BuildRows();
        }
        finally
        {
            _loading = false;
        }
    }

#if DEBUG
    /// <summary>โหมดตรวจ UI (--auto-confirm): ข้ามกล่องยืนยัน (ใช้กับ PreviewToggle/PreviewPurge เพราะกล่องยืนยันเป็น modal ที่สคริปต์กดไม่ได้)</summary>
    public static bool AutoConfirm { get; set; }

    /// <summary>โหมดตรวจ UI (--toggle-module=key): สลับสวิตช์ของโมดูลนั้นเหมือนผู้ใช้กดสวิตช์ (วิ่งผ่าน ModuleToggle_Click จริงทั้งเส้น)</summary>
    public void PreviewToggle(string key)
    {
        foreach (DependencyObject child in ModuleRowsPanel.Children)
        {
            if (FindToggle(child, key) is { } toggle)
            {
                toggle.IsChecked = !toggle.IsChecked;
                ModuleToggle_Click(toggle, new RoutedEventArgs());
                return;
            }
        }
    }

    /// <summary>โหมดตรวจ UI (--purge-module=key): เลือกโมดูลในกล่องลบข้อมูลแล้วกดปุ่มลบ (ข้ามกล่องยืนยันเมื่อ AutoConfirm)</summary>
    public void PreviewPurge(string key)
    {
        PurgeModuleCombo.SelectedItem = _modules.FirstOrDefault(m => m.Key == key);
        PurgeButton_Click(PurgeButton, new RoutedEventArgs());
    }

    private static System.Windows.Controls.Primitives.ToggleButton? FindToggle(DependencyObject node, string key)
    {
        if (node is System.Windows.Controls.Primitives.ToggleButton { Tag: ModuleDetailDto m } t && m.Key == key)
        {
            return t;
        }
        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++)
        {
            if (FindToggle(System.Windows.Media.VisualTreeHelper.GetChild(node, i), key) is { } found)
            {
                return found;
            }
        }
        return null;
    }

    /// <summary>โหมดตรวจ UI (--modules-sample): ข้อมูลตัวอย่างแทนการเรียก Server</summary>
    public static bool PreviewSampleData { get; set; }

    /// <summary>โหมดตรวจ UI: โมดูลที่ "ปิด" ในข้อมูลตัวอย่าง</summary>
    public static string? PreviewOff { get; set; }

    private static List<ModuleDetailDto> PreviewModules()
    {
        var off = (PreviewOff ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return new List<ModuleDetailDto>
        {
            new() { Key = "website", Name = "Website Control", DbFile = "website.db", SizeBytes = 1_450_000, Enabled = !off.Contains("website") },
            new() { Key = "signin", Name = "Sign-in นักเรียน", DbFile = "signin.db", SizeBytes = 260_000, Enabled = !off.Contains("signin") },
            new() { Key = "teaching", Name = "เครื่องมือสอน", DbFile = "teaching.db", SizeBytes = 40_000, Enabled = !off.Contains("teaching") },
        };
    }
#endif

    private static string FormatSize(long bytes) =>
        bytes >= 1_048_576 ? $"{bytes / 1_048_576.0:0.0} MB" : bytes >= 1024 ? $"{bytes / 1024.0:0} KB" : $"{bytes} B";

    private void BuildRows()
    {
        ModuleRowsPanel.Children.Clear();

        // Core - เปิดเสมอ (ไม่มีสวิตช์)
        ModuleRowsPanel.Children.Add(CreateRow(
            name: "Core", badge: "เปิดเสมอ",
            description: "เครื่อง, ผังที่นั่ง, กฎโปรแกรม, Live View, ผู้ใช้, Logs, สำรองข้อมูล, รหัสฉุกเฉิน",
            dependency: null, meta: "core.db + activitylog.db", toggle: null, isLast: false));

        for (var i = 0; i < _modules.Count; i++)
        {
            var module = _modules[i];
            Infos.TryGetValue(module.Key, out var info);

            var toggle = new System.Windows.Controls.Primitives.ToggleButton
            {
                Style = (Style)FindResource("ModuleSwitch"),
                IsChecked = module.Enabled,
                Content = module.Enabled ? "เปิด" : "ปิด",
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
                Tag = module,
            };
            System.Windows.Automation.AutomationProperties.SetName(toggle, $"เปิด/ปิดโมดูล {module.Name}");
            toggle.Click += ModuleToggle_Click;

            ModuleRowsPanel.Children.Add(CreateRow(
                module.Name, null, info?.Description ?? string.Empty, info?.Dependency,
                $"{module.DbFile} · {FormatSize(module.SizeBytes)}", toggle, isLast: i == _modules.Count - 1));
        }

        // ตัวเลือกลบข้อมูล: เฉพาะโมดูลที่ปิดอยู่
        var closed = _modules.Where(m => !m.Enabled).ToList();
        PurgeModuleCombo.ItemsSource = closed;
        PurgeModuleCombo.SelectedIndex = closed.Count > 0 ? 0 : -1;
        PurgeModuleCombo.IsEnabled = closed.Count > 0;
        PurgeButton.IsEnabled = closed.Count > 0;
        PurgeHintText.Text = closed.Count > 0
            ? string.Empty
            : "ยังไม่มีโมดูลที่ปิดอยู่ - ปิดโมดูลที่ต้องการก่อน จึงจะลบข้อมูลของโมดูลนั้นได้ (RemoteBridge ไม่มีฐานข้อมูลให้ลบ)";
    }

    private Border CreateRow(string name, string? badge, string description, string? dependency, string meta,
        System.Windows.Controls.Primitives.ToggleButton? toggle, bool isLast)
    {
        var row = new Grid { Margin = new Thickness(0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });

        var text = new StackPanel { Margin = new Thickness(16, 12, 16, 12) };
        var title = new StackPanel { Orientation = Orientation.Horizontal };
        title.Children.Add(new TextBlock
        {
            Text = name,
            Style = (Style)FindResource("Body"),
            FontWeight = FontWeights.SemiBold,
        });
        if (badge is not null)
        {
            var badgeBorder = new Border
            {
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(8, 1, 8, 1),
                Margin = new Thickness(8, 0, 0, 0),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = badge, FontSize = 11, FontWeight = FontWeights.SemiBold },
            };
            badgeBorder.SetResourceReference(Border.BorderBrushProperty, "Brush.Border.Default");
            title.Children.Add(badgeBorder);
        }
        text.Children.Add(title);
        text.Children.Add(new TextBlock
        {
            Text = description,
            Style = (Style)FindResource("Caption"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 3, 0, 0),
        });
        if (!string.IsNullOrEmpty(dependency))
        {
            var dep = new TextBlock
            {
                Text = dependency,
                Style = (Style)FindResource("Caption"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 3, 0, 0),
            };
            dep.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Accent.Default");
            text.Children.Add(dep);
        }
        Grid.SetColumn(text, 0);
        row.Children.Add(text);

        var metaText = new TextBlock
        {
            Text = meta,
            Style = (Style)FindResource("Caption"),
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };
        Grid.SetColumn(metaText, 1);
        row.Children.Add(metaText);

        FrameworkElement right = toggle is not null ? toggle : new TextBlock
        {
            Text = "ปิดไม่ได้",
            Style = (Style)FindResource("Caption"),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        right.Margin = new Thickness(0, 0, 16, 0);
        Grid.SetColumn(right, 2);
        row.Children.Add(right);

        var outer = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, isLast ? 0 : 1),
            Child = row,
        };
        outer.SetResourceReference(Border.BorderBrushProperty, "Brush.Border.Default");
        return outer;
    }

    private async void ModuleToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_apiClient is null || sender is not System.Windows.Controls.Primitives.ToggleButton box || box.Tag is not ModuleDetailDto module)
        {
            return;
        }

        var wantEnabled = box.IsChecked == true;

        if (!wantEnabled)
        {
            // ยืนยันก่อนปิดทุกครั้ง - บอกผลที่เครื่องนักเรียนชัดๆ (ข้อความตาม docs/wireframes/m0-modules)
            var effects = Infos.TryGetValue(module.Key, out var info) ? info.OffEffects : Array.Empty<string>();
            var message = string.Join("\n", effects.Select(x => "• " + x.Replace("<b>", string.Empty).Replace("</b>", string.Empty)));
            if (!ConfirmOrAuto(() => ConfirmWindow.Show(message, $"ปิดโมดูล \"{module.Name}\"?", Window.GetWindow(this), "ปิดโมดูล", danger: true)))
            {
                box.IsChecked = true;
                return;
            }
        }

#if DEBUG
        if (PreviewSampleData)
        {
            module.Enabled = wantEnabled;
            PreviewOff = string.Join(',', _modules.Where(m => !m.Enabled).Select(m => m.Key));
            BuildRows();
            return;
        }
#endif

        box.IsEnabled = false;
        var (success, message2) = await _apiClient.SetModuleEnabledAsync(module.Key, wantEnabled);
        if (!success)
        {
            ToastService.Error(message2);
            box.IsChecked = !wantEnabled;
            box.IsEnabled = true;
            return;
        }

        ToastService.Success(wantEnabled
            ? $"เปิดโมดูล {module.Name} แล้ว"
            : $"ปิดโมดูล {module.Name} แล้ว · เครื่องนักเรียนรับค่าภายใน ~30 วิ");
        await LoadAsync();
        ModulesChanged?.Invoke();
    }

    private static bool ConfirmOrAuto(Func<bool> show)
    {
#if DEBUG
        if (AutoConfirm)
        {
            return true;
        }
#endif
        return show();
    }

    private async void PurgeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_apiClient is null || PurgeModuleCombo.SelectedItem is not ModuleDetailDto module)
        {
            return;
        }

        var message =
            $"จะลบข้อมูลทั้งหมดของโมดูล \"{module.Name}\" ({module.DbFile}) ออกถาวร\n\n"
            + "• ระบบสำรองข้อมูลทั้งชุดไว้ให้ก่อนอัตโนมัติ (เก็บในโฟลเดอร์สำรองของ Server)\n"
            + "• ข้อมูลของโมดูลอื่นและ Core ไม่ถูกแตะ\n"
            + "• เปิดโมดูลกลับมาจะเริ่มจากค่าตั้งต้นเหมือนติดตั้งใหม่";
        if (!ConfirmOrAuto(() => ConfirmWindow.ShowWithTypeToConfirm(message, "ลบข้อมูลของโมดูล", module.Name, Window.GetWindow(this), "ลบข้อมูล")))
        {
            return;
        }

#if DEBUG
        if (PreviewSampleData)
        {
            ToastService.Info("โหมดตรวจ UI: ไม่ได้ลบข้อมูลจริง");
            return;
        }
#endif

        PurgeButton.IsEnabled = false;
        var (success, resultMessage, result) = await _apiClient.PurgeModuleDataAsync(module.Key, module.Name);
        PurgeButton.IsEnabled = true;
        if (!success)
        {
            ToastService.Error(resultMessage);
            return;
        }

        ToastService.Success($"ลบข้อมูลโมดูล {module.Name} แล้ว · สำรองไว้ที่ {result?.BackupDirectory}");
        await LoadAsync();
    }
}
