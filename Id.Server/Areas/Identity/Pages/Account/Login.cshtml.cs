#nullable disable

using System.Security.Claims;
using Id.Lib.Entities;
using Id.Lib.Oidc;
using Id.Server.Models;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Id.Server.Areas.Identity.Pages.Account
{
    public class LoginModel : PageModel
    {
        private readonly SignInManager<ApplicationUser> _signInManager;
        private readonly ILogger<LoginModel> _logger;

        private readonly UserManager<ApplicationUser> _userManager;

        public LoginModel(SignInManager<ApplicationUser> signInManager, UserManager<ApplicationUser> userManager, ILogger<LoginModel> logger)
        {
            _signInManager = signInManager;
            _userManager = userManager;
            _logger = logger;
        }

        [BindProperty]
        public InputModel Input { get; set; }

        public IList<AuthenticationScheme> ExternalLogins { get; set; }

        public string ReturnUrl { get; set; }

        [TempData]
        public string ErrorMessage { get; set; }

        public async Task OnGetAsync(string returnUrl = null)
        {
            if (!string.IsNullOrEmpty(ErrorMessage))
            {
                ModelState.AddModelError(string.Empty, ErrorMessage);
            }

            returnUrl ??= Url.Content("~/");

            // Clear the existing external cookie to ensure a clean login process
            await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);

            ExternalLogins = (await _signInManager.GetExternalAuthenticationSchemesAsync()).ToList();

            ReturnUrl = returnUrl;
        }

        public async Task<IActionResult> OnPostAsync(string returnUrl = null)
        {
            returnUrl ??= Url.Content("~/");

            ExternalLogins = (await _signInManager.GetExternalAuthenticationSchemesAsync()).ToList();

            if (ModelState.IsValid)
            {
                // This doesn't count login failures towards account lockout
                // To enable password failures to trigger account lockout, set lockoutOnFailure: true
                var result = await _signInManager.PasswordSignInAsync(Input.Email, Input.Password, Input.RememberMe, lockoutOnFailure: false);
                if (result.Succeeded)
                {
                    _logger.LogInformation("User logged in.");
                    return LocalRedirect(Url.IsLocalUrl(returnUrl) ? returnUrl : Url.Content("~/"));
                }
                if (result.RequiresTwoFactor)
                {
                    return RedirectToPage("./LoginWith2fa", new { ReturnUrl = returnUrl, RememberMe = Input.RememberMe });
                }
                if (result.IsLockedOut)
                {
                    _logger.LogWarning("User account locked out.");
                    return RedirectToPage("./Lockout");
                }
                else
                {
                    ModelState.AddModelError(string.Empty, "Invalid login attempt.");
                    return Page();
                }
            }

            // If we got this far, something failed, redisplay form
            return Page();
        }

        /// <summary>
        /// Options for navigator.credentials.get(). Always without a user: only discoverable passkeys are offered,
        /// so the answer never tells whether an e-mail exists. The challenge is kept in a short-lived cookie.
        /// </summary>
        public async Task<IActionResult> OnPostPasskeyOptionsAsync()
        {
            var optionsJson = await _signInManager.MakePasskeyRequestOptionsAsync(null);
            return Content(optionsJson, "application/json");
        }

        /// <summary>passkeys.js reports browser errors here: the server sees nothing else when navigator.credentials.get() fails.</summary>
        public IActionResult OnPostPasskeyError(string name, string message)
        {
            _logger.LogWarning("Passkey login failed in the browser: {Name}: {Message}", Truncate(name), Truncate(message));
            return new NoContentResult();
        }

        /// <summary>
        /// Passkey login. No 2FA step: the passkey proves the device and the device verified the user,
        /// as SignInManager.PasskeySignInAsync does. That method can't sign in persistently, so this does the same steps itself.
        /// </summary>
        public async Task<IActionResult> OnPostPasskeyAsync(string credentialJson, bool rememberMe, string returnUrl = null)
        {
            returnUrl = Url.IsLocalUrl(returnUrl) ? returnUrl : Url.Content("~/");
            ReturnUrl = returnUrl;
            ExternalLogins = (await _signInManager.GetExternalAuthenticationSchemesAsync()).ToList();
            ModelState.Clear(); // e-mail and password are not part of a passkey login

            if (string.IsNullOrWhiteSpace(credentialJson))
                return PasskeyFailed("No passkey was received from the browser.");

            PasskeyAssertionResult<ApplicationUser> assertion;
            try
            {
                assertion = await _signInManager.PerformPasskeyAssertionAsync(credentialJson);
            }
            catch (InvalidOperationException ex) // no assertion underway, e.g. the challenge cookie expired
            {
                _logger.LogWarning(ex, "Passkey login without a pending challenge.");
                return PasskeyFailed("The passkey request expired. Try again.");
            }
            if (!assertion.Succeeded)
            {
                _logger.LogWarning("Passkey assertion failed: {Reason}", assertion.Failure.Message);
                return PasskeyFailed("Invalid login attempt.");
            }

            var user = assertion.User;
            if (!await _signInManager.CanSignInAsync(user))
            {
                _logger.LogWarning("Passkey login not allowed for user {UserId}.", user.Id);
                return PasskeyFailed("Invalid login attempt.");
            }
            if (await _userManager.IsLockedOutAsync(user))
            {
                _logger.LogWarning("User {UserId} is locked out.", user.Id);
                return RedirectToPage("./Lockout");
            }

            // Store the new signature counter, as SignInManager.PasskeySignInAsync does
            var updated = await _userManager.AddOrUpdatePasskeyAsync(user, assertion.Passkey);
            if (!updated.Succeeded)
            {
                _logger.LogWarning("Could not update the passkey of user {UserId}: {Errors}", user.Id, string.Join(", ", updated.Errors.Select(e => e.Code)));
                return PasskeyFailed("Invalid login attempt.");
            }

            await _userManager.ResetAccessFailedCountAsync(user);
            // amr "hwk" (RFC 8176): proof of a key held on a device. SessionClaims adds sid, idp and auth_time.
            await _signInManager.SignInWithClaimsAsync(user, rememberMe, [new Claim(JwtClaimTypes.AuthenticationMethod, "hwk")]);
            _logger.LogInformation("User {UserId} logged in with a passkey.", user.Id);
            return LocalRedirect(returnUrl);
        }

        private PageResult PasskeyFailed(string message)
        {
            ModelState.AddModelError(string.Empty, message);
            return Page();
        }

        private static string Truncate(string value) => value is { Length: > 300 } ? value[..300] : value;
    }
}
