using Id.Lib.Entities;
using Id.Lib.Sessions;
using Id.Server.Oidc.Session;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Id.Server.Areas.Identity.Pages.Account.Manage;

/// <summary>
/// The user's login sessions ("devices") and the apps that hold refresh tokens from them.
/// Every query and revoke is scoped to the signed-in user's id, so a posted id of someone else's
/// session matches nothing.
/// </summary>
public class DevicesModel(
    UserManager<ApplicationUser> userManager,
    SignInManager<ApplicationUser> signInManager,
    UserSessionService sessions,
    ILogger<DevicesModel> logger) : PageModel
{
    public IReadOnlyList<DeviceSession> SignedIn { get; private set; } = [];
    public IReadOnlyList<DeviceSession> SignedOut { get; private set; } = [];
    public string? CurrentSessionId { get; private set; }

    [TempData] public string? StatusMessage { get; set; }

    public async Task<IActionResult> OnGetAsync()
    {
        if (userManager.GetUserId(User) is not { } userId)
            return NotFound("Unable to load user.");

        CurrentSessionId = await CurrentSessionIdAsync();
        var all = await sessions.ListForUserAsync(userId);
        SignedIn = all.Where(d => d.SignedIn)
            .OrderByDescending(d => d.SessionId == CurrentSessionId) // this device first
            .ToList();
        SignedOut = all.Where(d => !d.SignedIn).ToList();
        return Page();
    }

    public async Task<IActionResult> OnPostSignOutAsync(string? sessionId)
    {
        if (userManager.GetUserId(User) is not { } userId)
            return NotFound();

        await sessions.RevokeSessionAsync(userId, sessionId);
        logger.LogInformation("User {UserId} signed out session {SessionId}.", userId, sessionId);
        if (sessionId is not null && sessionId == await CurrentSessionIdAsync())
        {
            await signInManager.SignOutAsync();
            return RedirectToPage("/Index", new { area = "" });
        }
        StatusMessage = "The device is signed out.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostSignOutOthersAsync()
    {
        if (userManager.GetUserId(User) is not { } userId)
            return NotFound();
        if (await CurrentSessionIdAsync() is not { } current)
            return Fail("Your current session could not be found. Log out and in again.");

        await sessions.RevokeOtherSessionsAsync(userId, current);
        logger.LogInformation("User {UserId} signed out all other sessions.", userId);
        StatusMessage = "All other devices are signed out.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostRevokeAppAsync(string? sessionId, string clientId)
    {
        if (userManager.GetUserId(User) is not { } userId)
            return NotFound();

        var removed = await sessions.RevokeAppAsync(userId, sessionId, clientId);
        if (removed == 0)
            return Fail("The app access was not found.");
        logger.LogInformation("User {UserId} removed refresh tokens of client {ClientId} in session {SessionId}.", userId, clientId, sessionId);
        StatusMessage = "The app can no longer get new tokens. It stops working when its current token expires.";
        return RedirectToPage();
    }

    private async Task<string?> CurrentSessionIdAsync() =>
        SessionClaims.Read(await HttpContext.AuthenticateAsync(IdentityConstants.ApplicationScheme))?.SessionId;

    private RedirectToPageResult Fail(string message)
    {
        StatusMessage = "Error: " + message;
        return RedirectToPage();
    }
}
