using System.Buffers.Text;
using Id.Lib.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Id.Server.Areas.Identity.Pages.Account.Manage;

/// <summary>
/// List, add, rename and remove the user's passkeys (AspNetUserPasskeys).
/// All calls are page handlers, so Razor Pages checks the antiforgery token. No JSON API needed.
/// </summary>
public class PasskeysModel(UserManager<ApplicationUser> userManager, SignInManager<ApplicationUser> signInManager, ILogger<PasskeysModel> logger)
    : PageModel
{
    public const int MaxNameLength = 100;

    public sealed record PasskeyItem(string CredentialId, string Name, DateTimeOffset CreatedAt);

    public IReadOnlyList<PasskeyItem> Passkeys { get; private set; } = [];

    [TempData] public string? StatusMessage { get; set; }

    public async Task<IActionResult> OnGetAsync()
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
            return NotFound("Unable to load user.");

        Passkeys = (await userManager.GetPasskeysAsync(user))
            .OrderBy(p => p.CreatedAt)
            .Select(p => new PasskeyItem(Base64Url.EncodeToString(p.CredentialId), p.Name ?? "Passkey", p.CreatedAt))
            .ToList();
        return Page();
    }

    /// <summary>Step 1 (fetch): the options for navigator.credentials.create(). The challenge is kept in a short-lived cookie.</summary>
    public async Task<IActionResult> OnPostCreationOptionsAsync()
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
            return NotFound();

        var optionsJson = await signInManager.MakePasskeyCreationOptionsAsync(new PasskeyUserEntity
        {
            Id = user.Id,
            Name = user.UserName ?? user.Id,
            DisplayName = user.UserName ?? user.Id,
        });
        return Content(optionsJson, "application/json");
    }

    /// <summary>passkeys.js reports browser errors here: the server sees nothing else when navigator.credentials.create() fails.</summary>
    public IActionResult OnPostPasskeyError(string? name, string? message)
    {
        logger.LogWarning("Passkey registration failed in the browser for user {UserId}: {Name}: {Message}",
            userManager.GetUserId(User), Truncate(name), Truncate(message));
        return new NoContentResult();
    }

    /// <summary>Step 2 (form post): verify the new credential and store it.</summary>
    public async Task<IActionResult> OnPostCreateAsync(string? credentialJson, string? name)
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
            return NotFound();
        if (string.IsNullOrWhiteSpace(credentialJson))
            return Fail("No passkey was received from the browser.");

        PasskeyAttestationResult attestation;
        try
        {
            attestation = await signInManager.PerformPasskeyAttestationAsync(credentialJson);
        }
        catch (InvalidOperationException ex) // no attestation underway, e.g. the state cookie expired
        {
            logger.LogWarning(ex, "Passkey attestation for user {UserId} had no state.", user.Id);
            return Fail("The passkey request expired. Try again.");
        }
        if (!attestation.Succeeded)
        {
            logger.LogWarning("Passkey attestation failed for user {UserId}: {Reason}", user.Id, attestation.Failure.Message);
            return Fail("The passkey could not be verified. Try again.");
        }

        attestation.Passkey.Name = CleanName(name) ?? DefaultName();
        var result = await userManager.AddOrUpdatePasskeyAsync(user, attestation.Passkey);
        if (!result.Succeeded)
        {
            logger.LogWarning("Could not store passkey for user {UserId}: {Errors}", user.Id, string.Join(", ", result.Errors.Select(e => e.Code)));
            return Fail("The passkey could not be saved.");
        }

        logger.LogInformation("User {UserId} added a passkey.", user.Id);
        StatusMessage = $"Passkey \"{attestation.Passkey.Name}\" is added. You can now log in with it.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostRenameAsync(string credentialId, string? name)
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
            return NotFound();
        var newName = CleanName(name);
        if (newName is null)
            return Fail("Enter a name.");

        var passkey = await FindAsync(user, credentialId);
        if (passkey is null)
            return Fail("The passkey was not found.");

        passkey.Name = newName;
        var result = await userManager.AddOrUpdatePasskeyAsync(user, passkey);
        if (!result.Succeeded)
        {
            logger.LogWarning("Could not rename passkey for user {UserId}: {Errors}", user.Id, string.Join(", ", result.Errors.Select(e => e.Code)));
            return Fail("The passkey could not be renamed.");
        }

        StatusMessage = $"The passkey is renamed to \"{newName}\".";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostDeleteAsync(string credentialId)
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
            return NotFound();
        var passkey = await FindAsync(user, credentialId);
        if (passkey is null)
            return Fail("The passkey was not found.");

        var result = await userManager.RemovePasskeyAsync(user, passkey.CredentialId);
        if (!result.Succeeded)
        {
            logger.LogWarning("Could not remove passkey for user {UserId}: {Errors}", user.Id, string.Join(", ", result.Errors.Select(e => e.Code)));
            return Fail("The passkey could not be removed.");
        }

        logger.LogInformation("User {UserId} removed a passkey.", user.Id);
        StatusMessage = $"Passkey \"{passkey.Name}\" is removed. Also remove it from your device or password manager.";
        return RedirectToPage();
    }

    private async Task<UserPasskeyInfo?> FindAsync(ApplicationUser user, string credentialId)
    {
        byte[] id;
        try
        {
            id = Base64Url.DecodeFromChars(credentialId);
        }
        catch (FormatException)
        {
            return null;
        }
        // Looks up by user and credential id, so another user's passkey is never found
        return await userManager.GetPasskeyAsync(user, id);
    }

    private RedirectToPageResult Fail(string message)
    {
        StatusMessage = "Error: " + message;
        return RedirectToPage();
    }

    private static string? CleanName(string? name)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return null;
        return trimmed.Length <= MaxNameLength ? trimmed : trimmed[..MaxNameLength];
    }

    private string DefaultName()
    {
        var agent = Request.Headers.UserAgent.ToString();
        var device = agent switch
        {
            _ when agent.Contains("iPhone") || agent.Contains("iPad") => "iPhone/iPad",
            _ when agent.Contains("Android") => "Android",
            _ when agent.Contains("Mac OS") => "Mac",
            _ when agent.Contains("Windows") => "Windows",
            _ when agent.Contains("Linux") => "Linux",
            _ => null,
        };
        return device is null ? "Passkey" : $"Passkey ({device})";
    }

    private static string? Truncate(string? value) => value is { Length: > 300 } ? value[..300] : value;
}
