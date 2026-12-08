using Microsoft.AspNetCore.Antiforgery;

namespace OnionProcOparetor.OnlineConsole.Services;

/// <summary>
/// M0-3 (2026-11-10): small plain endpoints the statically-rendered shell needs (it has no circuit, so no C# handlers).
/// POST /ui/nav-groups saves which menu groups this account collapsed - to the Server (per account), not to the
/// browser, because OnlineConsole is opened from phones/other PCs and the same account should see the same menu.
/// Same antiforgery + cookie rules as AuthEndpoints.
/// </summary>
public static class UiEndpoints
{
    public sealed record SaveNavGroupsRequest(List<string>? Groups);

    public static void Map(WebApplication app)
    {
        app.MapPost("/ui/nav-groups", async (HttpContext context, ApiClient apiClient, IAntiforgery antiforgery, SaveNavGroupsRequest req) =>
        {
            try
            {
                await antiforgery.ValidateRequestAsync(context);
            }
            catch (AntiforgeryValidationException)
            {
                return Results.BadRequest();
            }

            if (!AuthSessionClaims.TryAttach(apiClient, context.User))
            {
                return Results.Unauthorized();
            }

            var ok = await apiClient.SaveCollapsedNavGroupsAsync(req.Groups ?? new List<string>());
            return ok ? Results.NoContent() : Results.StatusCode(StatusCodes.Status502BadGateway);
        }).RequireAuthorization();
    }
}
