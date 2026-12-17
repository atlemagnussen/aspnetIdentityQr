using System.Security.Claims;
using System.Security.Cryptography;
using Id.Lib.Data;
using Id.Lib.Entities;
using Id.Lib.Oidc;
using Id.Lib.Sessions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace Id.Server.Oidc.Session;

/// <summary>
/// Server-side sessions for the Identity application cookie (table ServerSideSessions, as Duende had it).
/// The cookie holds only a random key; the ticket lives in the row, encrypted. Deleting the row ends the
/// session on the next request, which is what "sign out this device" needs.
///
/// Uses its own DbContext scope, so a save here never flushes the request's other pending changes.
/// </summary>
public sealed class ServerSideTicketStore(
    IServiceScopeFactory scopes,
    IDataProtectionProvider dataProtection,
    TimeProvider time,
    ILogger<ServerSideTicketStore> logger) : ITicketStore
{
    /// <summary>How often a request updates "last active" (and the IP / User-Agent).</summary>
    public static readonly TimeSpan TouchInterval = TimeSpan.FromMinutes(5);

    private const int MaxUserAgentLength = 512;
    private readonly IDataProtector _protector = dataProtection.CreateProtector("Id.Server.ServerSideSessions.v1");

    public async Task<string> StoreAsync(AuthenticationTicket ticket, HttpContext httpContext, CancellationToken cancellationToken)
    {
        var key = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var now = time.GetUtcNow().UtcDateTime;
        var subject = ticket.Principal.FindFirstValue(JwtClaimTypes.Subject)
            ?? throw new InvalidOperationException("The session ticket has no sub claim.");

        var browserId = BrowserId.Issue(httpContext);

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdDbContext>();
        if (browserId is not null)
            await RemoveReplacedAsync(db, subject, browserId, cancellationToken);
        db.ServerSideSessions.Add(new ServerSideSession
        {
            Key = key,
            Scheme = ticket.AuthenticationScheme,
            SubjectId = subject,
            SessionId = SessionId(ticket),
            DisplayName = Truncate(ticket.Principal.FindFirstValue(JwtClaimTypes.Name), 100),
            Created = now,
            Renewed = now,
            Expires = ticket.Properties.ExpiresUtc?.UtcDateTime,
            Data = Envelope(ticket, httpContext).Serialize(),
        });
        await db.SaveChangesAsync(cancellationToken);
        return key;
    }

    public async Task<AuthenticationTicket?> RetrieveAsync(string key, HttpContext httpContext, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdDbContext>();
        var row = await db.ServerSideSessions.AsNoTracking().SingleOrDefaultAsync(s => s.Key == key, cancellationToken);
        var now = time.GetUtcNow().UtcDateTime;
        if (row is null || row.Expires <= now)
            return null;

        var data = ServerSideSessionData.Deserialize(row.Data);
        var ticket = data is null ? null : Unprotect(data.Ticket);
        if (data is null || ticket is null)
        {
            logger.LogWarning("Server-side session {Id} could not be read; ending it.", row.Id);
            return null;
        }

        if (now - row.Renewed >= TouchInterval)
        {
            var current = data with
            {
                UserAgent = UserAgent(httpContext),
                IpAddress = IpAddress(httpContext),
                BrowserId = BrowserId.Get(httpContext) ?? data.BrowserId,
                Hints = ClientHints.From(httpContext.Request.Headers) ?? data.Hints,
            };
            await db.ServerSideSessions.Where(s => s.Key == key).ExecuteUpdateAsync(u => u
                .SetProperty(s => s.Renewed, now)
                .SetProperty(s => s.Data, current.Serialize()), cancellationToken);
        }
        return ticket;
    }

    /// <summary>Sliding expiration and security stamp refresh. Never brings back a deleted session.</summary>
    public async Task RenewAsync(string key, AuthenticationTicket ticket, HttpContext httpContext, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdDbContext>();
        var now = time.GetUtcNow().UtcDateTime;
        var data = Envelope(ticket, httpContext).Serialize();
        var expires = ticket.Properties.ExpiresUtc?.UtcDateTime;
        await db.ServerSideSessions.Where(s => s.Key == key).ExecuteUpdateAsync(u => u
            .SetProperty(s => s.Renewed, now)
            .SetProperty(s => s.Expires, expires)
            .SetProperty(s => s.Data, data), cancellationToken);
    }

    public async Task RemoveAsync(string key, HttpContext httpContext, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdDbContext>();
        await db.ServerSideSessions.Where(s => s.Key == key).ExecuteDeleteAsync(cancellationToken);
    }

    /// <summary>
    /// A browser holds one Identity cookie, so when it logs in again its earlier sessions for this user
    /// can't be used anymore (the cookie was closed with the browser, or replaced). Delete them, so the
    /// Devices page shows each browser once. Their refresh tokens stay: apps keep working.
    /// </summary>
    private async Task RemoveReplacedAsync(IdDbContext db, string subject, string browserId, CancellationToken ct)
    {
        // Data is JSON in a text column, so filter in memory; a user has a handful of sessions.
        var rows = await db.ServerSideSessions.AsNoTracking()
            .Where(s => s.SubjectId == subject)
            .Select(s => new { s.Id, s.Data })
            .ToListAsync(ct);
        var replaced = rows.Where(r => ServerSideSessionData.Deserialize(r.Data)?.BrowserId == browserId)
            .Select(r => r.Id)
            .ToList();
        if (replaced.Count == 0)
            return;
        await db.ServerSideSessions.Where(s => replaced.Contains(s.Id)).ExecuteDeleteAsync(ct);
        logger.LogInformation("Removed {Count} earlier session(s) of user {UserId} in the same browser.", replaced.Count, subject);
    }

    // The cookie handler always calls the HttpContext overloads above.
    public Task<string> StoreAsync(AuthenticationTicket ticket) => throw new NotSupportedException();
    public Task RenewAsync(string key, AuthenticationTicket ticket) => throw new NotSupportedException();
    public Task<AuthenticationTicket?> RetrieveAsync(string key) => throw new NotSupportedException();
    public Task RemoveAsync(string key) => throw new NotSupportedException();

    private ServerSideSessionData Envelope(AuthenticationTicket ticket, HttpContext http) =>
        new(Convert.ToBase64String(_protector.Protect(TicketSerializer.Default.Serialize(ticket))), UserAgent(http), IpAddress(http),
            BrowserId.Get(http), ClientHints.From(http.Request.Headers));

    private AuthenticationTicket? Unprotect(string ticket)
    {
        try
        {
            return TicketSerializer.Default.Deserialize(_protector.Unprotect(Convert.FromBase64String(ticket)));
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return null;
        }
    }

    private static string? SessionId(AuthenticationTicket ticket) =>
        ticket.Properties.Items.TryGetValue(SessionClaims.SessionIdItem, out var sid) ? sid : null;

    private static string? UserAgent(HttpContext http) => Truncate(http.Request.Headers.UserAgent.ToString(), MaxUserAgentLength);

    private static string? IpAddress(HttpContext http) => http.Connection.RemoteIpAddress?.ToString();

    private static string? Truncate(string? value, int max) =>
        string.IsNullOrEmpty(value) ? null : value.Length <= max ? value : value[..max];
}
