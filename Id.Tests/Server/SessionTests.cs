using System.Net;
using Id.Lib.Data;
using Id.Lib.Entities;
using Id.Lib.Sessions;
using Id.Tests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Id.Tests.Server;

/// <summary>
/// Server-side sessions (ServerSideSessions) and the Devices page. Each test has its own user, so
/// "sign out everything" here never touches other tests' sessions.
/// </summary>
public class SessionTests(IdServerFactory app)
{
    private const string DevicesPage = "/Identity/Account/Manage/Devices";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Login_stores_the_session_server_side_with_device_info()
    {
        var (userId, userName) = await NewUserAsync();
        using var b = await LoginAsync(userName, "Mozilla/5.0 (X11; Linux x86_64; rv:140.0) Gecko/20100101 Firefox/140.0");

        var row = Assert.Single(await SessionsAsync(userId));
        Assert.NotNull(row.SessionId);
        Assert.Equal(userName, row.DisplayName);
        Assert.NotNull(row.Expires);
        var data = ServerSideSessionData.Deserialize(row.Data)!;
        Assert.Contains("Firefox", data.UserAgent);
        Assert.DoesNotContain(userId, data.Ticket); // ticket is encrypted

        var page = await b.Http.GetAsync(DevicesPage, Ct);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var html = await page.Content.ReadAsStringAsync(Ct);
        Assert.Contains("Firefox on Linux", html);
        Assert.Contains("This device", html);
    }

    [Fact]
    public async Task Signing_out_a_device_ends_its_cookie_and_refresh_tokens_at_once()
    {
        var (userId, userName) = await NewUserAsync();
        using var laptop = await LoginAsync(userName);
        var refresh = await RefreshTokenAsync(laptop);
        var laptopSid = Assert.Single(await SessionsAsync(userId)).SessionId;
        using var phone = await LoginAsync(userName);

        var response = await phone.PostFormAsync(DevicesPage, DevicesPage + "?handler=SignOut",
            new() { ["sessionId"] = laptopSid! });
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);

        Assert.True(await IsSignedOutAsync(laptop));
        Assert.Equal("invalid_grant", await RefreshErrorAsync(laptop, refresh));
        Assert.False(await IsSignedOutAsync(phone));
    }

    [Fact]
    public async Task Sign_out_others_keeps_only_the_current_device()
    {
        var (userId, userName) = await NewUserAsync();
        using var a = await LoginAsync(userName);
        var refreshA = await RefreshTokenAsync(a);
        using var b = await LoginAsync(userName);
        var refreshB = await RefreshTokenAsync(b);

        var response = await b.PostFormAsync(DevicesPage, DevicesPage + "?handler=SignOutOthers", []);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);

        Assert.True(await IsSignedOutAsync(a));
        Assert.Equal("invalid_grant", await RefreshErrorAsync(a, refreshA));
        Assert.False(await IsSignedOutAsync(b));
        Assert.Null(await RefreshErrorAsync(b, refreshB));
        Assert.Single(await SessionsAsync(userId));
    }

    [Fact]
    public async Task Removing_an_app_kills_its_refresh_token_but_keeps_the_session()
    {
        var (userId, userName) = await NewUserAsync();
        using var b = await LoginAsync(userName);
        var refresh = await RefreshTokenAsync(b);
        var sid = Assert.Single(await SessionsAsync(userId)).SessionId;

        var response = await b.PostFormAsync(DevicesPage, DevicesPage + "?handler=RevokeApp",
            new() { ["sessionId"] = sid!, ["clientId"] = IdServerFactory.Spa });
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);

        Assert.Equal("invalid_grant", await RefreshErrorAsync(b, refresh));
        Assert.False(await IsSignedOutAsync(b));
    }

    [Fact]
    public async Task Logout_removes_the_session_and_the_app_keeps_access_under_ended_sessions()
    {
        var (userId, userName) = await NewUserAsync();
        using var b = await LoginAsync(userName);
        var refresh = await RefreshTokenAsync(b);
        var sid = Assert.Single(await SessionsAsync(userId)).SessionId;

        var response = await b.PostFormAsync(DevicesPage, "/Identity/Account/Logout", []);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);

        Assert.Empty(await SessionsAsync(userId));
        using var scope = app.Services.CreateScope();
        var device = Assert.Single(await scope.ServiceProvider.GetRequiredService<UserSessionService>().ListForUserAsync(userId));
        Assert.False(device.SignedIn);
        Assert.Equal(sid, device.SessionId);
        Assert.Equal(IdServerFactory.Spa, Assert.Single(device.Apps).ClientId);
        Assert.Null(await RefreshErrorAsync(b, refresh)); // logout alone doesn't revoke refresh tokens (as Duende)
    }

    [Fact]
    public async Task Expired_or_deleted_session_row_signs_the_browser_out()
    {
        var (userId, userName) = await NewUserAsync();
        using var b = await LoginAsync(userName);

        await DbAsync(db => db.ServerSideSessions.Where(s => s.SubjectId == userId)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.Expires, DateTime.UtcNow.AddMinutes(-1)), Ct));
        Assert.True(await IsSignedOutAsync(b));
    }

    [Fact]
    public async Task Sign_out_everywhere_ends_all_sessions_and_refresh_tokens()
    {
        var (userId, userName) = await NewUserAsync();
        using var a = await LoginAsync(userName);
        var refresh = await RefreshTokenAsync(a);
        using var b = await LoginAsync(userName);

        using (var scope = app.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<UserSessionService>().RevokeAllAsync(userId);

        Assert.True(await IsSignedOutAsync(a));
        Assert.True(await IsSignedOutAsync(b));
        Assert.Equal("invalid_grant", await RefreshErrorAsync(a, refresh));
    }

    [Fact]
    public async Task Posting_another_users_session_id_changes_nothing()
    {
        var (victimId, victimName) = await NewUserAsync();
        using var victim = await LoginAsync(victimName);
        var victimSid = Assert.Single(await SessionsAsync(victimId)).SessionId;
        var (_, attackerName) = await NewUserAsync();
        using var attacker = await LoginAsync(attackerName);

        await attacker.PostFormAsync(DevicesPage, DevicesPage + "?handler=SignOut", new() { ["sessionId"] = victimSid! });

        Assert.False(await IsSignedOutAsync(victim));
    }

    // ---- helpers ----

    private async Task<(string Id, string UserName)> NewUserAsync()
    {
        using var scope = app.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var name = $"session-{Guid.NewGuid():N}@test.example";
        var user = new ApplicationUser { UserName = name, Email = name, EmailConfirmed = true };
        var result = await users.CreateAsync(user, IdServerFactory.Password);
        Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(e => e.Description)));
        return (user.Id, name);
    }

    private async Task<Browser> LoginAsync(string userName, string? userAgent = null)
    {
        var b = app.NewBrowser();
        if (userAgent is not null)
            b.Http.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        await b.LoginAsync("/", userName: userName);
        return b;
    }

    /// <summary>Runs the SPA flow with offline_access in the browser's session. Returns the refresh token.</summary>
    private static async Task<string> RefreshTokenAsync(Browser b)
    {
        var (p, verifier) = Browser.SpaRequest("openid offline_access");
        var code = await b.GetCodeAsync(p);
        var (status, body) = await b.TokenAsync(new()
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = IdServerFactory.Spa,
            ["code"] = code,
            ["redirect_uri"] = IdServerFactory.SpaRedirect,
            ["code_verifier"] = verifier,
        });
        Assert.Equal(HttpStatusCode.OK, status);
        return body.GetProperty("refresh_token").GetString()!;
    }

    /// <summary>Null when the refresh succeeds, else the error code.</summary>
    private static async Task<string?> RefreshErrorAsync(Browser b, string refreshToken)
    {
        var (status, body) = await b.TokenAsync(new()
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = IdServerFactory.Spa,
            ["refresh_token"] = refreshToken,
        });
        return status == HttpStatusCode.OK ? null : body.GetProperty("error").GetString();
    }

    private static async Task<bool> IsSignedOutAsync(Browser b)
    {
        var response = await b.Http.GetAsync(DevicesPage, Ct);
        if (response.StatusCode == HttpStatusCode.OK)
            return false;
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/Identity/Account/Login", Browser.Path(response.Headers.Location!));
        return true;
    }

    private Task<List<ServerSideSession>> SessionsAsync(string userId) =>
        DbAsync(db => db.ServerSideSessions.AsNoTracking().Where(s => s.SubjectId == userId).ToListAsync(Ct));

    private async Task<T> DbAsync<T>(Func<IdDbContext, Task<T>> query)
    {
        using var scope = app.Services.CreateScope();
        return await query(scope.ServiceProvider.GetRequiredService<IdDbContext>());
    }
}
