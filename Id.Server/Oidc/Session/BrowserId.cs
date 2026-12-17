using System.Security.Cryptography;
using Id.Lib.Sessions;
using Microsoft.AspNetCore.WebUtilities;

namespace Id.Server.Oidc.Session;

/// <summary>
/// Gives every browser a random, long-lived id (cookie <c>.Id.Browser</c>) and asks Chromium browsers for
/// their high-entropy client hints (Accept-CH). Both end up in the server-side session's device info.
///
/// The id is what tells "the same browser logged in again" from "another device": a browser holds one
/// Identity cookie, so when it logs in again its older sessions can never be used anymore, and
/// <see cref="ServerSideTicketStore"/> deletes them. It's not a secret and grants nothing.
/// </summary>
public static class BrowserId
{
    public const string CookieName = ".Id.Browser";
    private static readonly object ItemKey = new();

    /// <summary>Chrome caps cookie lifetime at 400 days; every visit renews it.</summary>
    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(400);

    public static IApplicationBuilder UseBrowserId(this IApplicationBuilder app) =>
        app.Use((context, next) =>
        {
            var id = context.Request.Cookies[CookieName];
            var isNew = id is null || id.Length != 22;
            if (isNew)
                id = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(16));
            context.Items[ItemKey] = new State(id!, isNew);

            context.Response.OnStarting(() =>
            {
                var response = context.Response;
                // Only pages: no need to touch the cookie on token or discovery calls from apps.
                if (response.ContentType?.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) == true)
                {
                    Write(context);
                    response.Headers["Accept-CH"] = ClientHints.AcceptCh;
                }
                return Task.CompletedTask;
            });
            return next(context);
        });

    /// <summary>
    /// This request's browser id, set on the response when the browser didn't have one yet, so a session
    /// started now keeps it even if the response is a redirect. Null outside the middleware.
    /// </summary>
    public static string? Issue(HttpContext context)
    {
        if (context.Items[ItemKey] is not State state)
            return null;
        if (state.IsNew && !context.Response.HasStarted)
            Write(context);
        return state.Id;
    }

    /// <summary>This request's browser id. Null outside the middleware.</summary>
    public static string? Get(HttpContext context) => (context.Items[ItemKey] as State)?.Id;

    private static void Write(HttpContext context)
    {
        var state = (State)context.Items[ItemKey]!;
        if (state.Written)
            return;
        state.Written = true;
        context.Response.Cookies.Append(CookieName, state.Id, new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Lax,
            IsEssential = true,
            MaxAge = Lifetime,
        });
    }

    private sealed class State(string id, bool isNew)
    {
        public string Id { get; } = id;
        public bool IsNew { get; } = isNew;
        public bool Written { get; set; }
    }
}
