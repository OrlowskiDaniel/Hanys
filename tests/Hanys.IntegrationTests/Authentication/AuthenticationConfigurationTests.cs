using System.Net;
using System.Reflection;
using Hanys.IntegrationTests.Api;
using Hanys.Web.Security.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;

namespace Hanys.IntegrationTests.Authentication;

/// <summary>Auth rules that need no database.</summary>
public sealed class AuthenticationConfigurationTests
{
    [Fact]
    public void Every_admin_page_requires_the_Admin_policy()
    {
        var adminPages = typeof(Program).Assembly.GetTypes()
            .Where(type => type.GetCustomAttributes<RouteAttribute>()
                .Any(route => route.Template.StartsWith(AuthenticationSetup.AdminAreaPath, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        Assert.NotEmpty(adminPages);
        Assert.All(adminPages, page => Assert.Contains(page.GetCustomAttributes<AuthorizeAttribute>(inherit: true),
            attribute => attribute.Policy == AuthorizationPolicies.Admin));
    }

    [Fact]
    public async Task Without_GitHub_credentials_the_app_runs_and_the_login_page_says_sign_in_is_off()
    {
        await using var factory = ApiFactory.Create();
        using var browser = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });

        var login = await browser.GetStringAsync("/account/login");
        var home = await browser.GetAsync("/");

        Assert.Contains("isn't configured", login);
        Assert.DoesNotContain("Sign in with GitHub", login);
        Assert.Equal(HttpStatusCode.OK, home.StatusCode);
    }

    [Fact]
    public async Task The_public_site_does_not_show_the_admin_link_or_set_an_auth_cookie()
    {
        await using var factory = ApiFactory.Create();
        using var browser = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });

        var response = await browser.GetAsync("/");

        Assert.DoesNotContain("href=\"/admin\"", await response.Content.ReadAsStringAsync());
        Assert.DoesNotContain(AuthTestHost.SetCookies(response), c => c.StartsWith("__Host-hanys-auth", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("/admin", true)]
    [InlineData("/projects?tab=1", true)]
    [InlineData("/", true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("admin", false)]
    [InlineData("//evil.example", false)]
    [InlineData("/\\evil.example", false)]
    [InlineData("https://evil.example", false)]
    [InlineData("/admin\r\nSet-Cookie: x=1", false)]
    public void Only_paths_on_this_site_are_local(string? url, bool expected) =>
        Assert.Equal(expected, ReturnUrls.IsLocal(url));

    [Fact]
    public void A_non_local_return_url_falls_back_to_the_admin_home() =>
        Assert.Equal("/admin", ReturnUrls.Sanitize("https://evil.example"));

    [Fact]
    public void The_allowlist_rejects_ids_that_cannot_be_GitHub_users()
    {
        var options = new AdminAccessOptions { GitHubUserIds = [42, 0, -7] };

        var errors = options.Validate().ToList();

        Assert.Equal(2, errors.Count);
        Assert.True(options.IsAllowed(42));
        Assert.False(options.IsAllowed(43));
    }
}
