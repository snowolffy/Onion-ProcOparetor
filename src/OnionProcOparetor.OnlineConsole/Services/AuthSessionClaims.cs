using System.Globalization;
using System.Security.Claims;

namespace OnionProcOparetor.OnlineConsole.Services;

/// <summary>
/// The Server's AuthToken (from POST /api/auth/login) has to survive from one HTTP request (the login
/// form post) to every later request/circuit for this browser, without re-prompting for a password. The
/// auth cookie is where that lives - these claims are what gets packed into it, and this class is the
/// one place that packs/unpacks them, used from three spots that would otherwise have to agree on claim
/// names by convention: the /login endpoint (packs), the Blazor circuit bootstrap in Routes.razor's code
/// (unpacks into the circuit's own scoped ApiClient), and the VNC WebSocket bridge (unpacks into a
/// throwaway ApiClient for that one request, since a raw WebSocket request isn't part of any Blazor
/// circuit and so never goes through the circuit bootstrap).
///
/// M0-3 (2026-11-10): the cookie also carries role / display name / account expiry / proctor scope from the
/// login response, so menus can be filtered without an extra round trip. These are for UX only - the Server
/// re-checks the role on every request (RolePolicy), so a tampered claim can't grant anything.
/// </summary>
public static class AuthSessionClaims
{
    private const string TokenClaim = "oc:token";
    private const string AdminIdClaim = "oc:adminId";
    private const string HasDefaultPasswordClaim = "oc:hasDefaultPassword";
    private const string RoleClaim = "oc:role";
    private const string DisplayNameClaim = "oc:displayName";
    private const string ExpiresClaim = "oc:accountExpires";
    private const string ProctorScopeClaim = "oc:proctorScope";

    public static ClaimsPrincipal BuildPrincipal(string username, string token, int adminId, bool hasDefaultPassword,
        string role = "Admin", string? displayName = null, DateTime? accountExpiresAt = null, string proctorScope = "AssignedOnly")
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.Name, username),
            new(TokenClaim, token),
            new(AdminIdClaim, adminId.ToString()),
            new(HasDefaultPasswordClaim, hasDefaultPassword ? "1" : "0"),
            new(RoleClaim, string.IsNullOrWhiteSpace(role) ? "Admin" : role),
            new(DisplayNameClaim, string.IsNullOrWhiteSpace(displayName) ? username : displayName),
            new(ProctorScopeClaim, string.IsNullOrWhiteSpace(proctorScope) ? "AssignedOnly" : proctorScope),
        };
        if (accountExpiresAt is not null)
        {
            claims.Add(new Claim(ExpiresClaim, accountExpiresAt.Value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, authenticationType: "OnlineConsoleCookie"));
    }

    /// <summary>Pack the current (just logged-in / re-attached) ApiClient session into a principal.</summary>
    public static ClaimsPrincipal BuildPrincipal(ApiClient apiClient, bool? hasDefaultPassword = null) =>
        BuildPrincipal(apiClient.Username!, apiClient.Token!, apiClient.AdminId, hasDefaultPassword ?? apiClient.HasDefaultPassword,
            apiClient.Role, apiClient.DisplayName, apiClient.AccountExpiresAt, apiClient.ProctorScope);

    /// <summary>Cookie lifetime: 12h (same as the Server's token) but never past the account's own expiry date.</summary>
    public static DateTimeOffset CookieExpiry(ApiClient apiClient)
    {
        var twelveHours = DateTimeOffset.UtcNow.AddHours(12);
        if (apiClient.AccountExpiresAt is { } expires)
        {
            var accountEnd = new DateTimeOffset(DateTime.SpecifyKind(expires, DateTimeKind.Utc));
            if (accountEnd < twelveHours)
            {
                return accountEnd;
            }
        }
        return twelveHours;
    }

    /// <summary>Restore a freshly-constructed (scoped) ApiClient's session state from the cookie's claims, without hitting /api/auth/login again.</summary>
    public static bool TryAttach(ApiClient apiClient, ClaimsPrincipal user)
    {
        if (user.Identity?.IsAuthenticated is not true)
        {
            return false;
        }

        var token = user.FindFirst(TokenClaim)?.Value;
        var username = user.Identity.Name;
        var adminIdText = user.FindFirst(AdminIdClaim)?.Value;
        var hasDefaultPasswordText = user.FindFirst(HasDefaultPasswordClaim)?.Value;

        if (string.IsNullOrEmpty(token) || string.IsNullOrEmpty(username) || !int.TryParse(adminIdText, out var adminId))
        {
            return false;
        }

        DateTime? expires = DateTime.TryParse(user.FindFirst(ExpiresClaim)?.Value, CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind, out var parsed) ? parsed : null;

        // A cookie issued before M0-3 has no role claim -> Admin (logging in again gives the real role).
        apiClient.AttachSession(token, username, adminId, hasDefaultPasswordText == "1",
            user.FindFirst(RoleClaim)?.Value ?? "Admin", expires,
            user.FindFirst(ProctorScopeClaim)?.Value ?? "AssignedOnly", user.FindFirst(DisplayNameClaim)?.Value);
        return true;
    }
}
