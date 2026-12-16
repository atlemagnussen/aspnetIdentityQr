using Id.Server.Services;
using Id.Tests.Infrastructure;

namespace Id.Tests.Server;

public class PageSecurityHeadersTests(IdServerFactory app)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Login_page_lets_forms_redirect_to_clients_and_external_providers()
    {
        using var b = app.NewBrowser();
        var response = await b.Http.GetAsync("/Identity/Account/Login", Ct);
        var csp = response.Headers.GetValues("Content-Security-Policy").Single();

        var formAction = csp.Split(';', StringSplitOptions.TrimEntries)
            .Single(d => d.StartsWith("form-action "))
            .Split(' ').Skip(1).ToList();
        Assert.Contains("'self'", formAction);
        Assert.Contains(IdServerFactory.SpaOrigin, formAction);           // redirect + post-logout URIs
        Assert.Contains("https://conf.test", formAction);
        Assert.Contains(IdServerFactory.RpBase, formAction);
        Assert.Contains("https://accounts.google.com", formAction);
        Assert.Contains("https://login.microsoftonline.com", formAction);
        Assert.Contains("frame-ancestors 'self'", csp);
        Assert.Contains("object-src 'none'", csp);
    }

    [Fact]
    public async Task Non_html_responses_get_no_csp()
    {
        using var b = app.NewBrowser();
        var response = await b.Http.GetAsync("/.well-known/openid-configuration", Ct);
        Assert.False(response.Headers.Contains("Content-Security-Policy"));
    }

    [Theory]
    [InlineData("https://App.Test:8443/cb?x=1", "https://app.test:8443")]
    [InlineData("http://localhost:5057/popup.html", "http://localhost:5057")]
    [InlineData("com.example.app:/callback", "com.example.app:")]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("data:text/html,x", null)]
    [InlineData("/relative", null)]
    [InlineData("", null)]
    public void Source_for_uri(string uri, string? expected) =>
        Assert.Equal(expected, PageSecurityHeaders.SourceFor(uri));
}
