using System.Security.Claims;

namespace OnionProcOparetor.OnlineConsole.Services;

/// <summary>
/// M0-3 (2026-11-10): the menu is built from (modules that are on) ∩ (pages the role may see) - the same rule and the
/// same group order as the WPF Console (docs/wireframes/m0-sidebar, m0-roles, m0-oc-menu). Each page declares its
/// group, owning module (null = Core, cannot be switched off) and the roles that see it; hidden pages are removed
/// from the menu entirely (never greyed out) and a group with no visible page disappears with them.
///
/// This is UX only: the Server enforces roles (RolePolicy) and answers 503 module_disabled for an off module,
/// so a stale menu can never grant access. Keep this table and Console's DashboardWindow.NavMenu.cs in step.
/// </summary>
public static class NavCatalog
{
    public const string Admin = "Admin";
    public const string Teacher = "Teacher";
    public const string Proctor = "Proctor";

    public sealed record Group(string Id, string Title);

    /// <param name="Href">route without the leading slash ("" = Clients)</param>
    /// <param name="Group">group id; "" = not shown in the menu (still guarded by role/module)</param>
    /// <param name="Module">owning module key; null = Core</param>
    public sealed record Page(string Href, string Label, string Icon, string Group, string? Module, string[] Roles);

    // Order = order on screen (same as the Console sidebar).
    public static readonly Group[] Groups =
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

    private static readonly string[] AdminTeacher = { Admin, Teacher };
    private static readonly string[] AdminOnly = { Admin };
    private static readonly string[] ProctorOnly = { Proctor };
    private static readonly string[] OtherThanAdmin = { Teacher, Proctor };
    private static readonly string[] All = { Admin, Teacher, Proctor };

    public static readonly Page[] Pages =
    {
        new("", "Clients", "monitor", "classroom", null, AdminTeacher),
        new("raise-hand", "คิวยกมือ", "alert-triangle", "teaching", "teaching", AdminTeacher),
        // M1-5: real proctor page. Admin/Teacher see it only while the exam module is on; the Proctor entry is Core (module null)
        // on purpose: ending a round must stay reachable when the module is off (Server /api/exam-control passes the module gate),
        // and a role-home page that the guard bounces would loop.
        new("proctor", "คุมสอบ", "check-circle", "exam", "exam", AdminTeacher),
        new("proctor", "คุมสอบ", "check-circle", "exam", null, ProctorOnly),
        new("exam-results", "ผลสอบ", "file-text", "exam", "exam", AdminTeacher),
        // M1-8: a Proctor sees the entry; the page lists only rounds whose set has "ProctorCanSeeResults" on (Server decides: 403 otherwise)
        // and explains politely when there are none
        new("exam-results", "ผลสอบ", "file-text", "exam", "exam", ProctorOnly),
        // Teacher sees website rules read-only (no add/edit/delete buttons) - see WebsiteRules.razor
        new("website-rules", "Website Control", "wifi", "web", "website", AdminTeacher),
        new("rules", "กฎโปรแกรม", "shield", "rules", null, AdminOnly),
        new("program-review", "Program Review", "search", "rules", null, AdminOnly),
        new("attendance", "ประวัติการใช้เครื่อง", "clock", "students", "signin", AdminTeacher),
        new("logs", "Logs", "file-text", "logs", null, AdminTeacher),
        new("audit-log", "Audit Log", "clock", "logs", null, AdminTeacher),
        new("users", "ผู้ใช้", "users", "system", null, AdminOnly),
        new("modules", "โมดูล", "list", "system", null, AdminOnly),
        new("settings", "ตั้งค่า", "settings", "system", null, AdminOnly),
        // Teacher/Proctor have no "system" group; the same Settings page (theme, my password) lives under "account"
        new("settings", "ตั้งค่า", "settings", "account", null, OtherThanAdmin),

        // routes reached from other pages (not menu entries) - listed so the role/module guard knows them
        new("screen-view", "ดูหน้าจอ", "video", "", null, AdminTeacher),
        new("open-url", "เปิด URL/โปรแกรม", "send", "", "teaching", AdminTeacher),
        new("change-password", "เปลี่ยนรหัสผ่าน", "settings", "", null, All),
    };

    public static bool IsAllowed(Page page, string role, ISet<string>? enabledModules) =>
        page.Roles.Contains(role) && (page.Module is null || enabledModules is null || enabledModules.Contains(page.Module));

    /// <summary>Does <paramref name="path"/> (e.g. "/screen-view/abc") belong to this page?</summary>
    public static bool Matches(Page page, string path)
    {
        var p = path.TrimEnd('/').ToLowerInvariant();
        if (page.Href.Length == 0)
        {
            return p.Length == 0 || p.StartsWith("/screen-view");
        }
        var h = "/" + page.Href;
        return p == h || p.StartsWith(h + "/");
    }

    /// <summary>
    /// May this role open this path right now? Unknown routes (login, session-expired, 404 ...) are not guarded here.
    /// "settings" is listed twice (system / account) - any matching entry that allows the role is enough.
    /// </summary>
    public static bool IsPathAllowed(string path, string role, ISet<string>? enabledModules)
    {
        var matches = Pages.Where(pg => Matches(pg, path)).ToList();
        return matches.Count == 0 || matches.Any(pg => IsAllowed(pg, role, enabledModules));
    }

    /// <summary>Where a role starts / is sent when it lands on a page it may not see.</summary>
    public static string HomeFor(string role) => role == Proctor ? "/proctor" : "/";

    public static string RoleDisplayName(string role) => role == Proctor ? "ผู้คุมสอบ" : role;

    /// <summary>Role stored in the auth cookie (UX only). Missing claim (cookie from before M0-3) = Admin.</summary>
    public static string RoleOf(ClaimsPrincipal? user) => user?.FindFirst("oc:role")?.Value is { Length: > 0 } r ? r : Admin;
}

/// <summary>What the menu needs for one request/circuit: role, which modules are on and which groups this account collapsed.</summary>
public sealed class NavState
{
    public string Role { get; init; } = NavCatalog.Admin;

    /// <summary>null = could not ask the Server - treat every module as on (never hide everything by mistake)</summary>
    public HashSet<string>? EnabledModules { get; init; }

    public HashSet<string> CollapsedGroups { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    public IEnumerable<NavCatalog.Page> VisiblePages => NavCatalog.Pages.Where(p => p.Group.Length > 0 && NavCatalog.IsAllowed(p, Role, EnabledModules));

    public bool ModuleOn(string module) => EnabledModules is null || EnabledModules.Contains(module);
}

/// <summary>
/// Loads <see cref="NavState"/> once per scope (one per static render / Blazor circuit): re-attaches the session from the
/// cookie, then asks the Server for the module list and this account's collapsed groups in parallel.
/// </summary>
public sealed class NavStateService
{
    private readonly ApiClient _api;
    private Task<NavState>? _state;

    public NavStateService(ApiClient api) => _api = api;

    public Task<NavState> GetAsync(ClaimsPrincipal? user) => _state ??= LoadAsync(user);

    private async Task<NavState> LoadAsync(ClaimsPrincipal? user)
    {
        if (!_api.IsLoggedIn && user is not null)
        {
            AuthSessionClaims.TryAttach(_api, user);
        }

        if (!_api.IsLoggedIn)
        {
            return new NavState { Role = NavCatalog.RoleOf(user) };
        }

        var modulesTask = _api.GetModulesAsync();
        // a proctor can only reach a few endpoints (RolePolicy) - skip the prefs call, there is nothing to collapse anyway
        var prefsTask = _api.IsProctor ? Task.FromResult(new HashSet<string>(StringComparer.OrdinalIgnoreCase)) : _api.GetCollapsedNavGroupsAsync();
        await Task.WhenAll(modulesTask, prefsTask);

        var modules = modulesTask.Result;
        return new NavState
        {
            Role = _api.Role,
            EnabledModules = modules is null ? null : new HashSet<string>(modules.Where(m => m.Enabled).Select(m => m.Key), StringComparer.OrdinalIgnoreCase),
            CollapsedGroups = prefsTask.Result,
        };
    }
}
