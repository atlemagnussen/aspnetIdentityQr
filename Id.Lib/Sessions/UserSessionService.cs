using System.Text.Json;
using Id.Lib.Data;
using Id.Lib.Oidc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Id.Lib.Sessions;

/// <summary>
/// What one ServerSideSessions row holds in its Data column. The ticket is encrypted (only the ID server
/// reads it); the device info is plain, so listing sessions needs no Data Protection.
/// <see cref="BrowserId"/> is the browser's own long-lived id (cookie <c>.Id.Browser</c>), so a new login
/// in the same browser can replace its older sessions. Rows written before a field existed read it as null.
/// </summary>
public sealed record ServerSideSessionData(
    string Ticket,
    string? UserAgent,
    string? IpAddress,
    string? BrowserId = null,
    ClientHints? Hints = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string Serialize() => JsonSerializer.Serialize(this, Json);

    public static ServerSideSessionData? Deserialize(string data)
    {
        try
        {
            return JsonSerializer.Deserialize<ServerSideSessionData>(data, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>
/// One login session of a user, as a "device": the ID server cookie session plus the refresh tokens that
/// clients got in that session (same sid). <see cref="SignedIn"/> is false when the cookie session is gone
/// (logged out or expired) but clients still hold refresh tokens from it.
/// </summary>
public sealed record DeviceSession(
    string SubjectId,
    string? UserName,
    string? SessionId,
    bool SignedIn,
    DeviceLabel? Device,
    string? IpAddress,
    IpLocation? Location,
    string? UserAgent,
    ClientHints? Hints,
    string? BrowserId,
    DateTime Created,
    DateTime? LastActive,
    DateTime? Expires,
    IReadOnlyList<AppAccess> Apps);

/// <summary>
/// A client's refresh tokens within one session (<see cref="TokenCount"/> of them still usable).
/// <see cref="LastIssued"/> is the newest one: with rotation, when the app last refreshed.
/// </summary>
public sealed record AppAccess(string ClientId, string? ClientName, int TokenCount, DateTime Created, DateTime LastIssued, DateTime? Expires);

/// <summary>
/// Lists and ends login sessions (ServerSideSessions) and refresh tokens (PersistedGrants). Shared by the
/// ID server (a user's own devices) and the admin app. Ending a session works at once: the ID server
/// reads the session row on every request.
/// </summary>
public class UserSessionService(IdDbContext db, TimeProvider time, IpLocator ipLocator)
{
    public Task<List<DeviceSession>> ListForUserAsync(string subjectId) =>
        ListAsync(db.ServerSideSessions.Where(s => s.SubjectId == subjectId),
            db.PersistedGrants.Where(g => g.SubjectId == subjectId));

    /// <summary>Signs out one session and removes the refresh tokens clients got in it.</summary>
    public async Task<int> RevokeSessionAsync(string subjectId, string? sessionId) =>
        await db.ServerSideSessions.Where(s => s.SubjectId == subjectId && s.SessionId == sessionId).ExecuteDeleteAsync()
        + await RefreshTokens(subjectId).Where(g => g.SessionId == sessionId).ExecuteDeleteAsync();

    /// <summary>Removes one client's refresh tokens from one session. The session stays signed in.</summary>
    public Task<int> RevokeAppAsync(string subjectId, string? sessionId, string clientId) =>
        RefreshTokens(subjectId).Where(g => g.SessionId == sessionId && g.ClientId == clientId).ExecuteDeleteAsync();

    /// <summary>Signs out every session except <paramref name="keepSessionId"/>, and removes their refresh tokens.</summary>
    public async Task<int> RevokeOtherSessionsAsync(string subjectId, string keepSessionId) =>
        await db.ServerSideSessions.Where(s => s.SubjectId == subjectId && s.SessionId != keepSessionId).ExecuteDeleteAsync()
        + await RefreshTokens(subjectId).Where(g => g.SessionId != keepSessionId).ExecuteDeleteAsync();

    /// <summary>Signs out every session of the user and removes all their refresh tokens.</summary>
    public async Task<int> RevokeAllAsync(string subjectId) =>
        await db.ServerSideSessions.Where(s => s.SubjectId == subjectId).ExecuteDeleteAsync()
        + await RefreshTokens(subjectId).ExecuteDeleteAsync();

    private IQueryable<Entities.PersistedGrant> RefreshTokens(string subjectId) =>
        db.PersistedGrants.Where(g => g.SubjectId == subjectId && g.Type == GrantTypes.RefreshToken);

    /// <summary>
    /// Groups live sessions and live refresh tokens by (user, sid). The filters choose whose: one user now,
    /// all users (or one client) for an admin view later.
    /// </summary>
    private async Task<List<DeviceSession>> ListAsync(IQueryable<Entities.ServerSideSession> sessionFilter, IQueryable<Entities.PersistedGrant> grantFilter)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var sessions = await sessionFilter.AsNoTracking()
            .Where(s => s.Expires == null || s.Expires > now)
            .ToListAsync();
        var grants = await grantFilter.AsNoTracking()
            .Where(g => g.Type == GrantTypes.RefreshToken && g.ConsumedTime == null && (g.Expiration == null || g.Expiration > now))
            .Select(g => new { g.SubjectId, g.SessionId, g.ClientId, g.CreationTime, g.Expiration })
            .ToListAsync();

        var clientIds = grants.Select(g => g.ClientId).Distinct().ToList();
        var clientNames = await db.Clients.AsNoTracking()
            .Where(c => clientIds.Contains(c.ClientId))
            .ToDictionaryAsync(c => c.ClientId, c => c.ClientName);

        var appsBySession = grants
            .GroupBy(g => (Subject: g.SubjectId ?? "", g.SessionId))
            .ToDictionary(
                s => s.Key,
                s => (IReadOnlyList<AppAccess>)s.GroupBy(g => g.ClientId)
                    .Select(c => new AppAccess(c.Key, clientNames.GetValueOrDefault(c.Key), c.Count(),
                        c.Min(g => g.CreationTime), c.Max(g => g.CreationTime), c.Max(g => g.Expiration)))
                    .OrderBy(a => a.ClientName ?? a.ClientId)
                    .ToList());

        var result = new List<DeviceSession>();
        foreach (var s in sessions)
        {
            var data = ServerSideSessionData.Deserialize(s.Data);
            appsBySession.Remove((s.SubjectId, s.SessionId), out var apps);
            result.Add(new DeviceSession(s.SubjectId, s.DisplayName, s.SessionId, SignedIn: true,
                DeviceLabel.From(data?.UserAgent, data?.Hints), data?.IpAddress, ipLocator.Locate(data?.IpAddress),
                data?.UserAgent, data?.Hints, data?.BrowserId, s.Created, s.Renewed, s.Expires, apps ?? []));
        }
        // Refresh tokens whose cookie session has ended: the clients still have access.
        foreach (var ((subject, sid), apps) in appsBySession)
            result.Add(new DeviceSession(subject, null, sid, SignedIn: false, null, null, null, null, null, null,
                apps.Min(a => a.Created), null, apps.Max(a => a.Expires), apps));

        return result
            .OrderByDescending(d => d.SignedIn)
            .ThenByDescending(d => d.LastActive ?? d.Created)
            .ToList();
    }
}

public static class UserSessionSetup
{
    public static IServiceCollection AddIdSessions(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<UserSessionService>();
        services.AddOptions<GeoIpOptions>().BindConfiguration("GeoIp");
        services.TryAddSingleton<IpLocator>();
        return services;
    }
}
