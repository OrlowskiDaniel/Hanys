using System.Reflection;
using Hanys.Web.Security.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;

namespace Hanys.IntegrationTests.Authentication;

/// <summary>
/// Which pages need the Admin policy, read from the compiled components. A new admin page placed
/// outside the Admin folder (which applies [Authorize] through _Imports.razor) fails here.
/// </summary>
public sealed class AuthorizationRulesTests
{
    private static readonly (Type Page, string[] Routes)[] Pages = typeof(AuthorizationPolicies).Assembly.GetTypes()
        .Where(type => typeof(IComponent).IsAssignableFrom(type))
        .Select(type => (type, type.GetCustomAttributes<RouteAttribute>().Select(route => route.Template).ToArray()))
        .Where(page => page.Item2.Length > 0)
        .ToArray();

    [Fact]
    public void Pages_are_found() => Assert.True(Pages.Length > 5);

    [Fact]
    public void Every_admin_page_requires_the_admin_policy()
    {
        var adminPages = Pages.Where(page => page.Routes.Any(IsAdminRoute)).ToArray();

        Assert.NotEmpty(adminPages);
        Assert.All(adminPages, page =>
        {
            var authorize = page.Page.GetCustomAttribute<AuthorizeAttribute>();
            Assert.True(authorize?.Policy == AuthorizationPolicies.Admin, $"{page.Page.Name} is under /admin without the Admin policy.");
        });
    }

    [Fact]
    public void Public_pages_need_no_sign_in()
    {
        // The portfolio is public; only /admin is behind sign-in.
        var guarded = Pages
            .Where(page => !page.Routes.Any(IsAdminRoute) && page.Page.GetCustomAttribute<AuthorizeAttribute>() is not null)
            .Select(page => page.Page.Name)
            .ToArray();

        Assert.Empty(guarded);
    }

    [Fact]
    public void Admin_pages_live_in_the_admin_folder()
    {
        Assert.All(Pages.Where(page => page.Routes.Any(IsAdminRoute)), page =>
            Assert.Equal("Hanys.Web.Components.Pages.Admin", page.Page.Namespace));
    }

    private static bool IsAdminRoute(string route) =>
        route.Equals("/admin", StringComparison.OrdinalIgnoreCase) || route.StartsWith("/admin/", StringComparison.OrdinalIgnoreCase);
}
