using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using AspNet.Security.OAuth.GitHub;
using Hanys.IntegrationTests.Api;
using Hanys.Web.Security.Authentication;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Hanys.IntegrationTests.Authentication;

/// <summary>
/// The real app with GitHub sign-in pointed at <see cref="FakeGitHub"/>, so a test can walk the
/// whole OAuth round trip: login page, POST to start, GitHub's redirect back with code and state,
/// code exchange, profile lookup, Identity sign-in.
/// </summary>
internal sealed partial class AuthTestHost : IAsyncDisposable
{
    public const long AdminGitHubId = 4242;

    private readonly List<long> _allowlist;

    public AuthTestHost(
        string connectionString,
        bool configureGitHub = true,
        IEnumerable<long>? allowlist = null,
        Action<IServiceCollection>? configure = null)
    {
        _allowlist = [.. allowlist ?? [AdminGitHubId]];
        var settings = new Dictionary<string, string?>();
        if (configureGitHub)
        {
            settings["Authentication:GitHub:ClientId"] = "test-client";
            settings["Authentication:GitHub:ClientSecret"] = "test-secret";
        }

        Factory = ApiFactory.Create(connectionString, settings, services =>
        {
            // The allowlist comes from this list, so a test can change it mid-session.
            services.PostConfigure<AdminAccessOptions>(options =>
            {
                options.GitHubUserIds.Clear();
                options.GitHubUserIds.AddRange(_allowlist);
            });
            services.PostConfigure<GitHubAuthenticationOptions>(GitHubAuthenticationDefaults.AuthenticationScheme,
                options => options.Backchannel = new HttpClient(GitHub));
            configure?.Invoke(services);
        });
    }

    public WebApplicationFactory<Program> Factory { get; }

    public FakeGitHub GitHub { get; } = new();

    /// <summary>HTTPS (the cookies are Secure), cookies kept, redirects not followed.</summary>
    public HttpClient CreateBrowser() => Factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        AllowAutoRedirect = false,
        HandleCookies = true
    });

    public void SetAllowlist(params long[] ids)
    {
        _allowlist.Clear();
        _allowlist.AddRange(ids);
        Factory.Services.GetRequiredService<IOptionsMonitorCache<AdminAccessOptions>>().Clear();
    }

    /// <summary>Loads a page and returns the antiforgery token from its form.</summary>
    public static async Task<string> GetFormTokenAsync(HttpClient browser, string path = "/account/login")
    {
        var html = await browser.GetStringAsync(path);
        var input = TokenInput().Match(html);
        Assert.True(input.Success, $"No antiforgery token on {path}.");
        return WebUtility.HtmlDecode(ValueAttribute().Match(input.Value).Groups[1].Value);
    }

    /// <summary>Starts sign-in from the login page and returns the redirect to GitHub.</summary>
    public static async Task<HttpResponseMessage> StartSignInAsync(HttpClient browser, string? returnUrl = null)
    {
        var token = await GetFormTokenAsync(browser);
        return await browser.PostAsync("/account/external-login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["returnUrl"] = returnUrl ?? ""
        }));
    }

    /// <summary>
    /// The whole round trip as GitHub user <paramref name="gitHubId"/>. Returns the response of
    /// the final step (the app's own callback), whose Location is where the user ends up.
    /// </summary>
    public async Task<HttpResponseMessage> SignInAsync(HttpClient browser, long gitHubId, string login = "octo-admin", string? returnUrl = null)
    {
        GitHub.User = new FakeGitHub.Profile(gitHubId, login);

        var toGitHub = await StartSignInAsync(browser, returnUrl);
        Assert.Equal(HttpStatusCode.Redirect, toGitHub.StatusCode);
        var state = QueryValue(toGitHub.Headers.Location!, "state");

        // GitHub sends the browser back with a code and the state it was given.
        var fromGitHub = await browser.GetAsync($"/signin-github?code=test-code&state={Uri.EscapeDataString(state)}");
        Assert.Equal(HttpStatusCode.Redirect, fromGitHub.StatusCode);
        Assert.Equal("/account/external-callback", fromGitHub.Headers.Location!.OriginalString);

        return await browser.GetAsync("/account/external-callback");
    }

    public static string QueryValue(Uri uri, string name) =>
        Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(uri.Query)[name].ToString();

    public static IEnumerable<string> SetCookies(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var values) ? values : [];

    public ValueTask DisposeAsync() => Factory.DisposeAsync();

    [GeneratedRegex("""<input[^>]*name="__RequestVerificationToken"[^>]*>""")]
    private static partial Regex TokenInput();

    [GeneratedRegex("value=\"([^\"]*)\"")]
    private static partial Regex ValueAttribute();
}

/// <summary>Answers the GitHub handler's back-channel calls: code exchange and profile.</summary>
internal sealed class FakeGitHub : HttpMessageHandler
{
    public sealed record Profile(long Id, string Login);

    public Profile User { get; set; } = new(AuthTestHost.AdminGitHubId, "octo-admin");

    public List<Uri> Requests { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request.RequestUri!);
        object body = request.RequestUri!.AbsolutePath switch
        {
            "/login/oauth/access_token" => new { access_token = "test-token", token_type = "bearer", scope = "" },
            "/user" => new { id = User.Id, login = User.Login, name = "Octo Admin" },
            _ => throw new InvalidOperationException($"Unexpected GitHub call: {request.RequestUri}")
        };
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(body) });
    }
}
