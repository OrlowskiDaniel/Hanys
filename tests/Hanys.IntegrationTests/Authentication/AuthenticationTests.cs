using System.Globalization;
using System.Net;
using Hanys.Infrastructure.Identity;
using Hanys.Infrastructure.Persistence;
using Hanys.IntegrationTests.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Hanys.IntegrationTests.Authentication;

/// <summary>GitHub sign-in, the Admin role, cookies and the /admin guard, through the real app and PostgreSQL.</summary>
[Collection(PostgresCollection.Name)]
public sealed class AuthenticationTests(PostgresFixture postgres) : IAsyncLifetime
{
    private AuthTestHost _host = null!;

    public async Task InitializeAsync()
    {
        _host = new AuthTestHost(postgres.ConnectionString);
        _host.CreateBrowser().Dispose(); // Starts the app, which applies migrations.

        // Each test starts with no accounts.
        await using var scope = _host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Users.ExecuteDeleteAsync();
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    private async Task<List<ApplicationUser>> UsersAsync()
    {
        await using var scope = _host.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Users.AsNoTracking().ToListAsync();
    }

    [Fact]
    public async Task An_anonymous_visit_to_admin_is_sent_to_the_login_page()
    {
        using var browser = _host.CreateBrowser();

        var response = await browser.GetAsync("/admin");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/account/login", response.Headers.Location!.AbsolutePath);
        Assert.Equal("/admin", AuthTestHost.QueryValue(response.Headers.Location, "ReturnUrl"));
    }

    [Fact]
    public async Task Any_path_under_admin_is_guarded_even_without_a_page()
    {
        using var browser = _host.CreateBrowser();

        var response = await browser.GetAsync("/admin/does-not-exist");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/account/login", response.Headers.Location!.AbsolutePath);
    }

    [Fact]
    public async Task An_allowlisted_GitHub_user_signs_in_gets_the_Admin_role_and_reaches_admin()
    {
        using var browser = _host.CreateBrowser();

        var callback = await _host.SignInAsync(browser, AuthTestHost.AdminGitHubId, login: "octo-admin");

        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        Assert.Equal("/admin", callback.Headers.Location!.OriginalString);

        var admin = await browser.GetAsync("/admin");
        Assert.Equal(HttpStatusCode.OK, admin.StatusCode);
        Assert.Contains("octo-admin", await admin.Content.ReadAsStringAsync());

        var user = Assert.Single(await UsersAsync());
        Assert.Equal(AuthTestHost.AdminGitHubId, user.GitHubUserId);
        Assert.Equal("octo-admin", user.UserName);
        Assert.Null(user.PasswordHash);
        await using var scope = _host.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.True(await users.IsInRoleAsync((await users.FindByIdAsync(user.Id.ToString()))!, HanysRoles.Admin));
    }

    [Fact]
    public async Task Only_the_public_profile_is_requested_and_no_token_is_kept()
    {
        using var browser = _host.CreateBrowser();

        var toGitHub = await AuthTestHost.StartSignInAsync(browser);

        var location = toGitHub.Headers.Location!;
        Assert.Equal("github.com", location.Host);
        Assert.Equal("", AuthTestHost.QueryValue(location, "scope"));
        Assert.Equal("S256", AuthTestHost.QueryValue(location, "code_challenge_method"));
        Assert.Equal("https://localhost/signin-github", AuthTestHost.QueryValue(location, "redirect_uri"));
    }

    [Fact]
    public async Task The_session_cookie_is_host_only_secure_http_only_lax_and_not_persistent()
    {
        using var browser = _host.CreateBrowser();

        var callback = await _host.SignInAsync(browser, AuthTestHost.AdminGitHubId);

        var cookie = Assert.Single(AuthTestHost.SetCookies(callback), c => c.StartsWith("__Host-hanys-auth=", StringComparison.Ordinal))
            .ToLowerInvariant();
        Assert.Contains("; secure", cookie);
        Assert.Contains("; httponly", cookie);
        Assert.Contains("; samesite=lax", cookie);
        Assert.Contains("; path=/", cookie);
        Assert.DoesNotContain("domain=", cookie);
        // A session cookie: gone when the browser closes.
        Assert.DoesNotContain("expires=", cookie);
        Assert.DoesNotContain("max-age=", cookie);
    }

    [Fact]
    public async Task The_external_cookie_is_cleared_once_signed_in()
    {
        using var browser = _host.CreateBrowser();

        var callback = await _host.SignInAsync(browser, AuthTestHost.AdminGitHubId);

        var external = Assert.Single(AuthTestHost.SetCookies(callback), c => c.StartsWith("__Host-hanys-external=", StringComparison.Ordinal));
        Assert.Contains("expires=Thu, 01 Jan 1970", external, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_GitHub_user_not_on_the_allowlist_is_refused_and_gets_no_account()
    {
        using var browser = _host.CreateBrowser();

        var callback = await _host.SignInAsync(browser, gitHubId: 999, login: "stranger");

        Assert.Equal("/account/access-denied", callback.Headers.Location!.OriginalString);
        Assert.DoesNotContain(AuthTestHost.SetCookies(callback), c => c.StartsWith("__Host-hanys-auth=", StringComparison.Ordinal));
        Assert.Empty(await UsersAsync());
        Assert.Equal(HttpStatusCode.Redirect, (await browser.GetAsync("/admin")).StatusCode);
    }

    [Fact]
    public async Task Removing_a_user_from_the_allowlist_ends_their_session_on_the_next_request()
    {
        using var browser = _host.CreateBrowser();
        await _host.SignInAsync(browser, AuthTestHost.AdminGitHubId);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/admin")).StatusCode);

        _host.SetAllowlist();

        var response = await browser.GetAsync("/admin");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/account/login", response.Headers.Location!.AbsolutePath);
    }

    [Fact]
    public async Task A_changed_security_stamp_ends_the_session()
    {
        // Stamps are normally checked every few minutes; check on every request instead.
        await using var host = new AuthTestHost(postgres.ConnectionString, configure: services =>
            services.Configure<SecurityStampValidatorOptions>(options => options.ValidationInterval = TimeSpan.Zero));
        using var browser = host.CreateBrowser();
        await host.SignInAsync(browser, AuthTestHost.AdminGitHubId);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/admin")).StatusCode);

        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByLoginAsync("GitHub", AuthTestHost.AdminGitHubId.ToString(CultureInfo.InvariantCulture)))!;
            await users.UpdateSecurityStampAsync(user);
        }

        var response = await browser.GetAsync("/admin");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/account/login", response.Headers.Location!.AbsolutePath);
    }

    [Theory]
    [InlineData("/projects", "/projects")]
    [InlineData("https://evil.example/", "/admin")]
    [InlineData("//evil.example/", "/admin")]
    [InlineData("/\\evil.example/", "/admin")]
    [InlineData("", "/admin")]
    public async Task The_return_url_is_followed_only_within_the_site(string returnUrl, string expected)
    {
        using var browser = _host.CreateBrowser();

        var callback = await _host.SignInAsync(browser, AuthTestHost.AdminGitHubId, returnUrl: returnUrl);

        Assert.Equal(expected, callback.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Starting_sign_in_without_an_antiforgery_token_is_refused()
    {
        using var browser = _host.CreateBrowser();

        var response = await browser.PostAsync("/account/external-login",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["returnUrl"] = "/admin" }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("expired", await response.Content.ReadAsStringAsync());
        Assert.Empty(_host.GitHub.Requests);
    }

    [Fact]
    public async Task Signing_out_needs_an_antiforgery_token_and_then_ends_the_session()
    {
        using var browser = _host.CreateBrowser();
        await _host.SignInAsync(browser, AuthTestHost.AdminGitHubId);

        var forged = await browser.PostAsync("/account/logout", new FormUrlEncodedContent(new Dictionary<string, string>()));
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/admin")).StatusCode);

        var token = await AuthTestHost.GetFormTokenAsync(browser, "/admin");
        var signOut = await browser.PostAsync("/account/logout", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["returnUrl"] = "/"
        }));

        Assert.Equal(HttpStatusCode.Redirect, signOut.StatusCode);
        Assert.Equal("/", signOut.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Redirect, (await browser.GetAsync("/admin")).StatusCode);
    }

    [Fact]
    public async Task A_callback_without_a_GitHub_login_goes_back_to_the_login_page()
    {
        using var browser = _host.CreateBrowser();

        var response = await browser.GetAsync("/account/external-callback");

        Assert.Equal("/account/login?error=failed", response.Headers.Location!.OriginalString);
        Assert.Empty(await UsersAsync());
    }

    [Fact]
    public async Task A_forged_GitHub_redirect_is_rejected_without_an_error_page()
    {
        using var browser = _host.CreateBrowser();

        var response = await browser.GetAsync("/signin-github?code=stolen&state=forged");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/account/login?error=failed", response.Headers.Location!.OriginalString);
        Assert.Empty(_host.GitHub.Requests);
    }

    [Fact]
    public async Task Admin_and_account_pages_are_not_cached_or_indexed()
    {
        using var browser = _host.CreateBrowser();
        await _host.SignInAsync(browser, AuthTestHost.AdminGitHubId);

        foreach (var path in new[] { "/admin", "/account/login" })
        {
            var response = await browser.GetAsync(path);
            Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
            Assert.Equal("noindex, nofollow", response.Headers.GetValues("X-Robots-Tag").Single());
        }
    }
}
