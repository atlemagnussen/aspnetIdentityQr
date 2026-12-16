using Id.Lib.Data;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Authentication.MicrosoftAccount;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Id.Server.Services;

/// <summary>
/// Content-Security-Policy for the server's HTML pages. The reverse proxy (BunkerWeb) adds
/// <c>form-action 'self'</c> to every response unless the upstream sends its own CSP
/// (KEEP_UPSTREAM_HEADERS). Browsers apply form-action to every redirect after a form post, so that
/// blocks the last step of a login: the login form posts here, we redirect to /connect/authorize,
/// and that redirects to the client's redirect_uri on another origin. The external login buttons
/// (post, then redirect to Google/Microsoft) hit the same rule.
/// So form-action also allows the origins of every enabled client's redirect and post-logout URIs,
/// read on each request like the rest of the client data, and the external providers' login pages.
/// A response that already has a CSP (the form_post page) keeps it.
/// </summary>
public static class PageSecurityHeaders
{
    private const string Fixed = "object-src 'none'; frame-ancestors 'self'";
    private static readonly HashSet<string> UnsafeSchemes = ["javascript", "data", "blob", "file", "filesystem"];

    public static IApplicationBuilder UsePageSecurityHeaders(this IApplicationBuilder app) =>
        app.Use((context, next) =>
        {
            context.Response.OnStarting(() => AddCspAsync(context));
            return next(context);
        });

    private static async Task AddCspAsync(HttpContext context)
    {
        var response = context.Response;
        if (response.Headers.ContainsKey("Content-Security-Policy"))
            return;
        // form-action is enforced by the page that posts the form, so only HTML needs it
        if (response.ContentType?.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) != true)
            return;

        var sources = await FormActionSourcesAsync(context);
        response.Headers.ContentSecurityPolicy = $"{Fixed}; form-action 'self' {string.Join(' ', sources)}";
    }

    private static async Task<IEnumerable<string>> FormActionSourcesAsync(HttpContext context)
    {
        var services = context.RequestServices;
        var db = services.GetRequiredService<IdDbContext>();
        var redirects = await db.Clients.AsNoTracking().Where(c => c.Enabled)
            .SelectMany(c => c.RedirectUris.Select(r => r.RedirectUri))
            .ToListAsync(context.RequestAborted);
        var postLogout = await db.Clients.AsNoTracking().Where(c => c.Enabled)
            .SelectMany(c => c.PostLogoutRedirectUris.Select(r => r.PostLogoutRedirectUri))
            .ToListAsync(context.RequestAborted);

        var external = new[]
        {
            services.GetRequiredService<IOptionsMonitor<GoogleOptions>>().Get(GoogleDefaults.AuthenticationScheme).AuthorizationEndpoint,
            services.GetRequiredService<IOptionsMonitor<MicrosoftAccountOptions>>().Get(MicrosoftAccountDefaults.AuthenticationScheme).AuthorizationEndpoint,
        };

        return redirects.Concat(postLogout).Concat(external)
            .Select(SourceFor)
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.Ordinal);
    }

    /// <summary>
    /// The CSP source for a URI: its origin for http(s), the bare scheme ("com.example.app:") for a
    /// native app's custom scheme. Null for anything that isn't an absolute URI.
    /// </summary>
    internal static string? SourceFor(string? uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed))
            return null;
        if (parsed.Scheme is "http" or "https")
            return parsed.GetLeftPart(UriPartial.Authority).ToLowerInvariant();
        if (UnsafeSchemes.Contains(parsed.Scheme))
            return null;
        // Uri has already checked the scheme's characters (letters, digits, + - .)
        return parsed.Scheme + ":";
    }
}
