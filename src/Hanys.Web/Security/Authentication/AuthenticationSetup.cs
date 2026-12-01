using AspNet.Security.OAuth.GitHub;
using Hanys.Infrastructure.Identity;
using Hanys.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Hanys.Web.Security.Authentication;

/// <summary>
/// Sign-in for the admin area. The public site stays anonymous; only <c>/admin</c> needs an account.
/// <list type="bullet">
/// <item>ASP.NET Core Identity stores accounts, roles and GitHub logins in PostgreSQL. There are
/// no passwords and no registration: accounts come only from GitHub sign-in.</item>
/// <item>GitHub OAuth proves who you are; <see cref="AdminAccessOptions"/> decides whether you get in.</item>
/// <item>The session is a cookie that ends with the browser session or after 8 idle hours,
/// and is re-checked against the database and the allowlist while it lives.</item>
/// </list>
/// </summary>
internal static class AuthenticationSetup
{
    public const string AuthCookieName = "__Host-hanys-auth";
    public const string ExternalCookieName = "__Host-hanys-external";
    public const string AntiforgeryCookieName = "__Host-hanys-antiforgery";

    public const string AdminAreaPath = "/admin";

    /// <summary>How often the session is checked against the database (account deleted, stamp changed).</summary>
    public static readonly TimeSpan RevalidationInterval = TimeSpan.FromMinutes(5);

    public static IServiceCollection AddHanysAuthentication(this IServiceCollection services)
    {
        services.AddOptions<AdminAccessOptions>()
            .BindConfiguration(AdminAccessOptions.SectionName)
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<AdminAccessOptions>>(new ValidateAdminAccess());
        services.AddOptions<GitHubSignInOptions>().BindConfiguration(GitHubSignInOptions.SectionName);

        services.AddIdentityCore<ApplicationUser>(options =>
            {
                // GitHub is the only way in; email and password settings never come into play.
                options.SignIn.RequireConfirmedAccount = false;
                options.User.RequireUniqueEmail = false;
                options.Lockout.AllowedForNewUsers = true;
            })
            .AddRoles<IdentityRole<Guid>>()
            .AddEntityFrameworkStores<ApplicationDbContext>()
            .AddSignInManager()
            .AddClaimsPrincipalFactory<HanysClaimsPrincipalFactory>();
        services.Configure<SecurityStampValidatorOptions>(options => options.ValidationInterval = RevalidationInterval);
        services.AddScoped<GitHubSignIn>();
        services.AddHttpContextAccessor();
        services.AddScoped<Hanys.Application.Interfaces.Identity.ICurrentActor, CurrentActor>();

        services.AddAuthentication(options =>
            {
                options.DefaultScheme = IdentityConstants.ApplicationScheme;
                options.DefaultSignInScheme = IdentityConstants.ExternalScheme;
            })
            .AddGitHub()
            .AddIdentityCookies();

        services.ConfigureApplicationCookie(ConfigureApplicationCookie);
        services.ConfigureExternalCookie(options =>
        {
            ApplyCookieDefaults(options.Cookie, ExternalCookieName);
            // Only has to last the round trip to GitHub and back.
            options.ExpireTimeSpan = TimeSpan.FromMinutes(10);
            options.SlidingExpiration = false;
        });

        // Configured lazily so test hosts and environment variables can supply the credentials.
        services.AddOptions<GitHubAuthenticationOptions>(GitHubAuthenticationDefaults.AuthenticationScheme)
            .Configure<IOptions<GitHubSignInOptions>>(ConfigureGitHub);

        services.AddAntiforgery(options =>
        {
            options.Cookie.Name = AntiforgeryCookieName;
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.SameSite = SameSiteMode.Strict;
        });

        services.AddAuthorizationBuilder().AddHanysPolicies();

        // Blazor: the circuit gets the cookie's user and re-checks it while the page stays open.
        services.AddCascadingAuthenticationState();
        services.AddScoped<AuthenticationStateProvider, AdminRevalidatingAuthenticationStateProvider>();
        return services;
    }

    /// <summary>
    /// Authentication and authorization, plus a guard on <c>/admin</c>: every request there must
    /// pass the Admin policy, whatever the page itself declares, and no admin or account response
    /// may be cached or indexed.
    /// </summary>
    public static IApplicationBuilder UseHanysAuthentication(this IApplicationBuilder app)
    {
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseWhen(IsPrivatePath, branch => branch.Use(async (context, next) =>
        {
            context.Response.OnStarting(() =>
            {
                context.Response.Headers.CacheControl = "no-store";
                context.Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
                return Task.CompletedTask;
            });

            if (context.Request.Path.StartsWithSegments(AdminAreaPath))
            {
                var authorization = context.RequestServices.GetRequiredService<IAuthorizationService>();
                var result = await authorization.AuthorizeAsync(context.User, AuthorizationPolicies.Admin);
                if (!result.Succeeded)
                {
                    await (context.User.Identity?.IsAuthenticated == true ? context.ForbidAsync() : context.ChallengeAsync());
                    return;
                }
            }

            await next(context);
        }));
        return app;
    }

    private static bool IsPrivatePath(HttpContext context) =>
        context.Request.Path.StartsWithSegments(AdminAreaPath) || context.Request.Path.StartsWithSegments("/account");

    private static void ConfigureApplicationCookie(CookieAuthenticationOptions options)
    {
        ApplyCookieDefaults(options.Cookie, AuthCookieName);
        // No "remember me": the cookie is a session cookie (isPersistent: false at sign-in), and
        // even an open session ends after 8 idle hours.
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;
        options.LoginPath = AccountPaths.Login;
        options.LogoutPath = AccountPaths.Logout;
        options.AccessDeniedPath = AccountPaths.AccessDenied;

        // Identity's security stamp check first (account deleted or stamp changed), then the
        // allowlist, which is cheap and runs on every request: removing a GitHub id from
        // configuration ends that session on its next request.
        options.Events.OnValidatePrincipal = async context =>
        {
            await SecurityStampValidator.ValidatePrincipalAsync(context);
            if (context.Principal is null)
            {
                return;
            }

            var access = context.HttpContext.RequestServices.GetRequiredService<IOptionsMonitor<AdminAccessOptions>>();
            if (!context.Principal.IsStillAllowed(access.CurrentValue))
            {
                context.RejectPrincipal();
                await context.HttpContext.SignOutAsync(IdentityConstants.ApplicationScheme);
            }
        };
    }

    /// <summary>
    /// <c>__Host-</c> cookies: the browser only accepts them over HTTPS, for this exact host
    /// (no subdomains) and path <c>/</c>. Not readable from JavaScript. <c>Lax</c>, not
    /// <c>Strict</c>: the sign-in finishes with a redirect from github.com, and a Strict cookie
    /// wouldn't be sent on it. State-changing requests are POSTs with antiforgery tokens.
    /// </summary>
    private static void ApplyCookieDefaults(CookieBuilder cookie, string name)
    {
        cookie.Name = name;
        cookie.HttpOnly = true;
        cookie.SecurePolicy = CookieSecurePolicy.Always;
        cookie.SameSite = SameSiteMode.Lax;
        cookie.Path = "/";
        cookie.Domain = null;
    }

    private static void ConfigureGitHub(GitHubAuthenticationOptions options, IOptions<GitHubSignInOptions> settings)
    {
        var gitHub = settings.Value;
        // The handler refuses to start without credentials. When none are set, placeholders keep
        // the app running; /account/external-login checks IsConfigured and never challenges.
        options.ClientId = gitHub.IsConfigured ? gitHub.ClientId! : "not-configured";
        options.ClientSecret = gitHub.IsConfigured ? gitHub.ClientSecret! : "not-configured";
        options.SignInScheme = IdentityConstants.ExternalScheme;

        // No scopes: the public profile (id and login) is all that's needed. The access token
        // can't touch repositories or private data, and it isn't kept.
        options.Scope.Clear();
        options.SaveTokens = false;
        options.UsePkce = true;

        options.CorrelationCookie.SecurePolicy = CookieSecurePolicy.Always;
        options.CorrelationCookie.SameSite = SameSiteMode.Lax;
        options.CorrelationCookie.HttpOnly = true;

        // Cancelled at GitHub, expired state, a replayed callback: back to the login page with a
        // fixed message instead of an exception page.
        options.Events.OnRemoteFailure = context =>
        {
            context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>()
                .CreateLogger(typeof(AuthenticationSetup).FullName!)
                .LogWarning("GitHub sign-in failed: {Reason}", context.Failure?.GetType().Name ?? "unknown");
            context.Response.Redirect(AccountPaths.LoginFailed);
            context.HandleResponse();
            return Task.CompletedTask;
        };
    }

    private sealed class ValidateAdminAccess : IValidateOptions<AdminAccessOptions>
    {
        public ValidateOptionsResult Validate(string? name, AdminAccessOptions options)
        {
            var errors = options.Validate().ToList();
            return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
        }
    }
}
