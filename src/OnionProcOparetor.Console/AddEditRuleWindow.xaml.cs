using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using OnionProcOparetor.Console.Models;
using OnionProcOparetor.Console.Services;
using OnionProcOparetor.UI.Controls;

namespace OnionProcOparetor.Console;

/// <summary>
/// ฟอร์มเดียวใช้ร่วมกัน 3 ทางเข้า - ตั้งใจไม่แยกเป็นคนละหน้าต่างเพื่อไม่ให้ field ของ Rule (Name/
/// PublisherName/ProcessNameContains/RequireSignedMatch/KillProcess/ActionCommand/ActionArguments/
/// IsEnabled) ต้องเขียนซ้ำ 3 ที่:
/// - Add mode: ฟอร์มว่าง กด SAVE แล้ว AddRuleAsync (Id == 0)
/// - Edit mode: prefill จาก RuleDto ที่มีอยู่แล้ว กด SAVE แล้ว UpdateRuleAsync แบบ in-place (เก็บ
///   Id/RuleOverride ของกฎเดิมไว้ครบ ไม่ต้องลบแล้วสร้างใหม่)
/// - Create-from-process mode: prefill PublisherName/ProcessNameContains/RequireSignedMatch จาก
///   process ที่ครูเลือกจาก RunningProcessesWindow ให้รีวิว/แก้ก่อนกด SAVE เสมอ (Id = 0 เหมือน Add)
/// </summary>
public partial class AddEditRuleWindow : UserControl
{
    /// <summary>UI-3b (2026-11-03): true = บันทึกสำเร็จ false = ยกเลิก</summary>
    public event Action<bool>? ResultChosen;

    private readonly ApiClient _apiClient;
    private readonly int _ruleId;


    /// <summary>Add mode - ฟอร์มว่าง</summary>
    public AddEditRuleWindow(ApiClient apiClient) : this(apiClient, existingRule: null, titleSuffix: null)
    {
    }

    /// <summary>Edit mode - prefill ทุก field จากกฎเดิม แก้แบบ in-place ไม่ลบแล้วสร้างใหม่</summary>
    public AddEditRuleWindow(ApiClient apiClient, RuleDto ruleToEdit)
        : this(apiClient, ruleToEdit, titleSuffix: $"แก้ไขกฎ - {ruleToEdit.Name}")
    {
    }

    /// <summary>
    /// Create-from-process mode - prefill จากโปรแกรมที่ครูเลือกจาก RunningProcessesWindow ให้รีวิว/
    /// แก้ก่อนกด SAVE เสมอ (ไม่บันทึกทันทีแบบ one-click) Id = 0 เพื่อให้ SAVE ไปทาง AddRuleAsync
    /// </summary>
    public AddEditRuleWindow(ApiClient apiClient, RunningProcessDto process)
        : this(apiClient, new RuleDto
        {
            Id = 0,
            Name = process.ProcessName,
            PublisherName = process.PublisherName ?? string.Empty,
            ProcessNameContains = process.ProcessName,
            RequireSignedMatch = process.IsSignedMatch,
            IsEnabled = true
        }, titleSuffix: $"เพิ่มกฎ - จาก {process.ProcessName}")
    {
    }

    private AddEditRuleWindow(ApiClient apiClient, RuleDto? existingRule, string? titleSuffix)
    {
        InitializeComponent();
        _apiClient = apiClient;
        _ruleId = existingRule?.Id ?? 0;

        Shell.Title = titleSuffix ?? "เพิ่มกฎโปรแกรม";

        NameBox.Text = existingRule?.Name ?? string.Empty;
        PublisherBox.Text = existingRule?.PublisherName ?? string.Empty;
        ProcessNameContainsBox.Text = existingRule?.ProcessNameContains ?? string.Empty;
        RequireSignedMatchCheckBox.IsChecked = existingRule?.RequireSignedMatch ?? true;
        KillProcessCheckBox.IsChecked = existingRule?.KillProcess ?? false;
        IsEnabledCheckBox.IsChecked = existingRule?.IsEnabled ?? true;
        ActionCommandBox.Text = existingRule?.ActionCommand ?? string.Empty;
        ActionArgumentsBox.Text = existingRule?.ActionArguments ?? string.Empty;
    }

    private async void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        var publisher = PublisherBox.Text.Trim();

        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(publisher))
        {
            StatusText.Text = "กรุณากรอกชื่อกฎและ Publisher อย่างน้อย";
            return;
        }

        var processNameContains = ProcessNameContainsBox.Text.Trim();
        var actionCommand = ActionCommandBox.Text.Trim();
        var actionArguments = ActionArgumentsBox.Text.Trim();

        var rule = new RuleDto
        {
            Id = _ruleId,
            Name = name,
            PublisherName = publisher,
            ProcessNameContains = string.IsNullOrEmpty(processNameContains) ? null : processNameContains,
            RequireSignedMatch = RequireSignedMatchCheckBox.IsChecked ?? true,
            KillProcess = KillProcessCheckBox.IsChecked ?? false,
            ActionCommand = string.IsNullOrEmpty(actionCommand) ? null : actionCommand,
            ActionArguments = string.IsNullOrEmpty(actionArguments) ? null : actionArguments,
            IsEnabled = IsEnabledCheckBox.IsChecked ?? true,
            RoomId = null // P1-C: แล็บมีห้องเดียว - กฎใช้กับทุกเครื่อง
        };

        StatusText.Text = "กำลังบันทึก...";
        var success = _ruleId == 0
            ? await _apiClient.AddRuleAsync(rule)
            : await _apiClient.UpdateRuleAsync(rule);

        if (success)
        {
            ResultChosen?.Invoke(true);
        }
        else
        {
            StatusText.Text = "บันทึกไม่สำเร็จ ลองใหม่อีกครั้ง";
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        ResultChosen?.Invoke(false);
    }

    /// <summary>
    /// UI-3b (2026-11-03): เปิดได้จาก 2 ที่ - DashboardWindow (owner = MainWindow มี DialogHost แล้ว)
    /// และ RunningProcessesWindow (UI-3c ยังไม่ย้าย ยังเป็น Window ลอยไม่มี DialogHost ของตัวเอง) -
    /// เลือกเส้นทางให้เองเหมือน ConfirmWindow.ShowViaHost ของ UI-3a: owner เป็น MainWindow ใช้
    /// DialogHost จริง ไม่ใช่ fallback เปิดเป็น Window ลอยแบบเดิมก่อน UI-3b (ยังใช้ AppDialogWindow
    /// style เดิม) - เมื่อ UI-3c ย้าย RunningProcessesWindow เป็น UserControl แล้ว ค่อยมาแก้เงื่อนไขนี้
    /// ให้ครอบคลุม owner ใหม่ด้วย ไม่ต้องแก้ call site ของ RunningProcessesWindow อีก
    /// </summary>
    public static async Task<bool> ShowViaHost(Window? owner, AddEditRuleWindow content)
    {
        if (owner is MainWindow mainWindow)
        {
            content.ResultChosen += r => mainWindow.DialogHost.CloseTop(r);
            return await mainWindow.DialogHost.ShowAsync<bool>(content);
        }

        var window = new Window
        {
            Owner = owner,
            SizeToContent = SizeToContent.WidthAndHeight,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            Style = (Style)Application.Current.FindResource("AppDialogWindow"),
            Content = content,
        };
        var result = false;
        content.ResultChosen += r => { result = r; window.Close(); };
        window.ShowDialog();
        return result;
    }
}
