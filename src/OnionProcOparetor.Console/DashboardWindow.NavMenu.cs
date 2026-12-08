using System.Windows;
using System.Windows.Controls;
using OnionProcOparetor.Console.Services;
using OnionProcOparetor.UI.Controls;

namespace OnionProcOparetor.Console;

/// <summary>
/// M0-3 (2026-11-10): เมนู sidebar สร้างจาก "รายการโมดูล + บทบาท" ตาม docs/wireframes/m0-sidebar / m0-roles
///
/// แต่ละหน้า (TabItem) ประกาศ 3 อย่างในตาราง <see cref="BuildNavPages"/> ด้านล่าง: กลุ่ม · โมดูลที่เป็นเจ้าของ
/// (null = Core) · บทบาทที่เห็น · เมนูที่เห็น = (โมดูลเปิดอยู่) ∩ (บทบาทมีสิทธิ์) · หน้าที่ไม่ผ่าน "ซ่อน" (Collapsed)
/// ไม่ใช่สีเทา · กลุ่มที่ไม่เหลือหน้าไหนหายทั้งกลุ่ม (หัวกลุ่มวาดโดยแถวแรกของกลุ่ม จึงหายไปเอง)
///
/// ลำดับกลุ่มกำหนดจากลำดับ TabItem ใน DashboardWindow.xaml (ต้องเรียงให้กลุ่มติดกันและตรงกับ <see cref="NavGroups"/>)
/// ไม่มีเมนู "ห้อง" - แล็บมีห้องเดียว (ผังที่นั่งยังไม่มีหน้าในแอปนี้ ดูรายงาน M0-3)
/// หัวกลุ่มเป็นป้ายเฉยๆ ไม่พับ (P2-L3 ตัดการพับออก - ค่าที่เคยเก็บที่ Server ไม่มีผลแล้ว)
/// </summary>
public partial class DashboardWindow
{
    private const string RoleAdmin = "Admin";
    private const string RoleTeacher = "Teacher";
    private const string RoleProctor = "Proctor";

    /// <summary>กลุ่มเมนู (รหัสใช้เก็บสถานะพับที่ Server / ชื่อไทยแสดงบนหัวกลุ่ม)</summary>
    private sealed record NavGroupDef(string Id, string Title);

    private static readonly NavGroupDef[] NavGroups =
    {
        new("classroom", "ห้องเรียน"),
        new("teaching", "เครื่องมือสอน"),
        new("exam", "สอบ"),
        new("web", "เว็บ"),
        new("rules", "กฎโปรแกรม"),
        new("students", "นักเรียน"),
        new("logs", "บันทึก"),
        new("system", "ระบบ"),
        new("account", "บัญชี"),
    };

    /// <param name="Tab">หน้า (TabItem)</param>
    /// <param name="GroupOf">รหัสกลุ่มตามบทบาท · "" = ไม่อยู่ในกลุ่ม (หน้าแรก)</param>
    /// <param name="Module">รหัสโมดูลเจ้าของหน้า · null = Core (ปิดไม่ได้)</param>
    /// <param name="Roles">บทบาทที่เห็นหน้านี้</param>
    private sealed record NavPageDef(TabItem Tab, Func<string, string> GroupOf, string? Module, string[] Roles);

    private List<NavPageDef>? _navPages;

    /// <summary>โมดูลที่เปิดอยู่ · null = ยังถามไม่สำเร็จ (ถือว่าเปิดทั้งหมด - Server ยังกันด้วย 503)</summary>
    private HashSet<string>? _enabledModules;

    private bool _navApplying;

    private static readonly string[] AllRoles = { RoleAdmin, RoleTeacher, RoleProctor };
    private static readonly string[] AdminOnly = { RoleAdmin };
    private static readonly string[] AdminTeacher = { RoleAdmin, RoleTeacher };
    private static readonly string[] ProctorOnly = { RoleProctor };

    /// <summary>บทบาทที่ใช้กรองเมนู · โหมดตรวจ UI (--as-teacher / --as-role=) override ได้เพราะไม่ได้ล็อกอินจริง</summary>
    private string NavRole =>
#if DEBUG
        PreviewNavRole is { Length: > 0 } previewRole ? previewRole
        : PreviewAsTeacher ? RoleTeacher
        :
#endif
        _apiClient.Role;

#if DEBUG
    /// <summary>โหมดตรวจ UI: บทบาทที่จำลอง (Admin/Teacher/Proctor)</summary>
    public string? PreviewNavRole { get; set; }

    /// <summary>โหมดตรวจ UI: รายการโมดูลที่ "ปิด" (คั่นด้วยจุลภาค เช่น website,signin)</summary>
    public string? PreviewModulesOff { get; set; }
#endif

    /// <summary>ชื่อบทบาทที่แสดงบนป้ายท้าย sidebar</summary>
    internal static string RoleDisplayName(string role) => role switch
    {
        RoleProctor => "ผู้คุมสอบ",
        _ => role
    };

    private List<NavPageDef> BuildNavPages() => new()
    {
        new(HomeTabItem, _ => "", null, AdminTeacher),
        new(ClientsTabItem, _ => "classroom", null, AdminTeacher),
        new(LiveViewTabItem, _ => "classroom", null, AdminTeacher),
        new(RaiseHandTabItem, _ => "teaching", "teaching", AdminTeacher),
        // P1-C: แจก/เก็บไฟล์เป็นหน้าในเมนู (Proctor เข้าไม่ได้ทั้งเมนูและ Server)
        new(FilesTabItem, _ => "teaching", "teaching", AdminTeacher),
        // ระบบสอบ (M1-4): ผู้คุมสอบเห็นแค่ "คุมสอบ" · ผลสอบ/ตรวจ + ชุดสอบ + คลังโจทย์ = Admin/Teacher (โมดูล exam)
        new(ProctorTabItem, _ => "exam", "exam", AllRoles),
        new(ExamSetsTabItem, _ => "exam", "exam", AdminTeacher),
        new(ExamBankTabItem, _ => "exam", "exam", AdminTeacher),
        // ผู้คุมสอบเห็นเมนูผลสอบด้วย (อ่านอย่างเดียว เฉพาะรอบที่เจ้าของชุดสอบเปิดให้ - M1-8)
        new(ExamGradeTabItem, _ => "exam", "exam", AllRoles),
        // Teacher เห็นกฎเว็บแบบอ่านอย่างเดียว (ปุ่มเพิ่ม/แก้/ลบถูกซ่อนใน ApplyWebsiteReadOnly)
        new(WebsiteControlTabItem, _ => "web", "website", AdminTeacher),
        new(RulesTabItem, _ => "rules", null, AdminOnly),
        new(ProgramReviewTabItem, _ => "rules", null, AdminOnly),
        new(AttendanceTabItem, _ => "students", "signin", AdminTeacher),
        new(LogsTabItem, _ => "logs", null, AdminTeacher),
        new(UsersTabItem, _ => "system", null, AdminOnly),
        new(ModulesTabItem, _ => "system", null, AdminOnly),
        // ตั้งค่า: Admin อยู่กลุ่ม "ระบบ" · บทบาทอื่นไม่เห็นกลุ่มระบบ จึงเข้าหน้าเดียวกัน (การแสดงผล/บัญชีของฉัน/เกี่ยวกับ) ผ่านกลุ่ม "บัญชี"
        new(SettingsTabItem, role => role == RoleAdmin ? "system" : "account", null, AllRoles),
    };

    private bool ModuleOn(string? module) => module is null || _enabledModules is null || _enabledModules.Contains(module);

    private void InitNavMenu()
    {
        _navPages = BuildNavPages();
        ApplyNavMenu();
    }

    private void DisposeNavMenu()
    {
    }

    /// <summary>
    /// คำนวณเมนูใหม่ทั้งหมดจาก (บทบาท, โมดูลที่เปิด, กลุ่มที่พับ, หน้าที่เลือกอยู่) · เรียกซ้ำได้ปลอดภัย
    /// ชุดเดียวกันให้ผลเหมือนเดิม (idempotent)
    /// </summary>
    private void ApplyNavMenu()
    {
        if (_navPages is null || _navApplying)
        {
            return;
        }

        _navApplying = true;
        try
        {
            var role = NavRole;
            bool Permitted(NavPageDef d) => d.Roles.Contains(role) && ModuleOn(d.Module);

            // หน้าที่เลือกอยู่ถูกซ่อน (ปิดโมดูล/บทบาทไม่มีสิทธิ์) -> ไปหน้าแรกที่เห็นได้ (ผู้คุมสอบ = หน้าคุมสอบ)
            var selected = _navPages.FirstOrDefault(d => ReferenceEquals(MainTabControl.SelectedItem, d.Tab));
            if (selected is null || !Permitted(selected))
            {
                var fallback = _navPages.FirstOrDefault(Permitted);
                if (fallback is not null)
                {
                    // ต้องเห็นก่อนถึงเลือกได้ (TabItem ที่ Collapsed เลือกแล้วเนื้อหาไม่ขึ้น)
                    fallback.Tab.Visibility = Visibility.Visible;
                    MainTabControl.SelectedItem = fallback.Tab;
                    selected = fallback;
                }
            }

            // รวมหน้าที่เห็นตามกลุ่ม (คงลำดับ TabItem)
            var firstInGroup = new Dictionary<string, NavPageDef>();
            foreach (var def in _navPages.Where(Permitted))
            {
                var groupId = def.GroupOf(role);
                if (groupId.Length == 0)
                {
                    continue;
                }

                firstInGroup.TryAdd(groupId, def);            }

            foreach (var def in _navPages)
            {
                if (!Permitted(def))
                {
                    def.Tab.Visibility = Visibility.Collapsed;
                    Nav.SetGroup(def.Tab, string.Empty);
                    Nav.SetRowHidden(def.Tab, false);
                    continue;
                }

                var groupId = def.GroupOf(role);
                if (groupId.Length == 0)
                {
                    def.Tab.Visibility = Visibility.Visible;
                    Nav.SetGroup(def.Tab, string.Empty);
                    Nav.SetRowHidden(def.Tab, false);
                    continue;
                }

                def.Tab.Visibility = Visibility.Visible;
                Nav.SetGroup(def.Tab, ReferenceEquals(firstInGroup[groupId], def)
                    ? NavGroups.First(g => g.Id == groupId).Title
                    : string.Empty);
                Nav.SetRowHidden(def.Tab, false);
            }

            Nav.SetUserRole(MainTabControl, RoleDisplayName(role));
            ApplyModuleDependentUi();
        }
        finally
        {
            _navApplying = false;
        }
    }

    /// <summary>ส่วนอื่นนอกเมนูที่ต้องตามโมดูล/บทบาท: การ์ดหน้าแรก, เมนู "คำสั่งอื่นๆ", ปุ่มของกฎเว็บ, หัวข้อในตั้งค่า</summary>
    private void ApplyModuleDependentUi()
    {
        HomePage.ApplyModules(_enabledModules);

        var teachingOn = ModuleOn("teaching");
        MoreActionsOpenUrlItem.Visibility = teachingOn ? Visibility.Visible : Visibility.Collapsed;
        MoreActionsFilesItem.Visibility = teachingOn ? Visibility.Visible : Visibility.Collapsed;
        InspectorMultiOpenUrlButton.Visibility = teachingOn ? Visibility.Visible : Visibility.Collapsed;
        InspectorMultiFilesButton.Visibility = teachingOn ? Visibility.Visible : Visibility.Collapsed;

        WebsiteControlPage.SetReadOnly(NavRole != RoleAdmin);
        SettingsPage.ApplyAccess(NavRole == RoleAdmin, _enabledModules);
    }

    /// <summary>
    /// ถาม Server ว่าโมดูลไหนเปิดอยู่ แล้วคำนวณเมนูใหม่ถ้ามีอะไรเปลี่ยน · เรียกตอนล็อกอินและทุกรอบ refresh
    /// (สวิตช์อาจถูกเปลี่ยนจาก Console/มือถือของ Admin คนอื่น) · ถามไม่ได้ = คงค่าเดิม
    /// </summary>
    private async Task RefreshModulesAsync()
    {
        var modules = await _apiClient.GetModulesAsync();
        if (modules is null)
        {
            return;
        }

        var enabled = new HashSet<string>(modules.Where(m => m.Enabled).Select(m => m.Key), StringComparer.OrdinalIgnoreCase);
        if (_enabledModules is not null && _enabledModules.SetEquals(enabled))
        {
            return;
        }

        _enabledModules = enabled;
        ApplyNavMenu();
    }

    /// <summary>โหลดโมดูลที่เปิด (ครั้งเดียวตอนล็อกอิน)</summary>
    private async Task LoadNavStateAsync()
    {
        _enabledModules = null;
        await RefreshModulesAsync();
        ApplyNavMenu();
    }

    /// <summary>ModulesPage ปิด/เปิดสวิตช์สำเร็จ - ถามใหม่ทันที (ไม่รอรอบ refresh)</summary>
    private async void OnModulesChanged() => await RefreshModulesAsync();
}
