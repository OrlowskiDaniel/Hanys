using AspNet.Security.OAuth.GitHub;
using Hanys.Application.Features.Audit;
using Hanys.Application.Interfaces.Persistence;
using Hanys.Infrastructure.Identity;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Hanys.Web.Security.Authentication;

internal static class AccountPaths
{
    public const string Login = "/account/login";
    public const string LoginFailed = "/account/login?error=failed";
    public const string LoginUnavailable = "/account/login?error=unavailable";
    public const string AccessDenied = "/account/access-denied";
    public const string ExternalLogin = "/account/external-login";
    public const string ExternalCallback = "/account/external-callback";
    public const string Logout = "/account/logout";
}

/// <summary>
/// The sign-in and sign-out endpoints. The pages that call them (<c>/account/login</c>,
/// <c>/admin</c>) are Blazor components; these are plain endpoints because signing in and out
/// sets cookies, which needs a real HTTP response rather than a SignalR circuit.
/// Both POSTs require a valid antiforgery token, so another site can't start a sign-in or sign
/// the admin out. They check it themselves instead of leaving it to the middleware: a rejected
/// request then gets a short explanation, not an empty 400 that the status code pages would
/// re-run as a POST to the not-found page.
/// </summary>
internal static class AccountEndpoints
{
    public static IEndpointRouteBuilder MapAccountEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost(AccountPaths.ExternalLogin, async (
                [FromForm] string? returnUrl,
                HttpContext context,
                IAntiforgery antiforgery,
                SignInManager<ApplicationUser> signInManager,
                IOptions<GitHubSignInOptions> gitHub) =>
            {
                if (!await antiforgery.IsRequestValidAsync(context))
                {
                    return FormExpired();
                }

                if (!gitHub.Value.IsConfigured)
                {
                    return Results.LocalRedirect(AccountPaths.LoginUnavailable);
                }

                var properties = signInManager.ConfigureExternalAuthenticationProperties(
                    GitHubAuthenticationDefaults.AuthenticationScheme, AccountPaths.ExternalCallback);
                // Carried through GitHub inside the encrypted state, never as a query string.
                properties.Items[GitHubSignIn.ReturnUrlItem] = ReturnUrls.Sanitize(returnUrl);
                return Results.Challenge(properties, [GitHubAuthenticationDefaults.AuthenticationScheme]);
            })
            .DisableAntiforgery()
            .ExcludeFromDescription();

        app.MapGet(AccountPaths.ExternalCallback, async (GitHubSignIn signIn) =>
                Results.LocalRedirect((await signIn.CompleteAsync()).RedirectTo))
            .ExcludeFromDescription();

        app.MapPost(AccountPaths.Logout, async (
                [FromForm] string? returnUrl,
                HttpContext context,
                IAntiforgery antiforgery,
                SignInManager<ApplicationUser> signInManager,
                AuditTrail audit,
                IUnitOfWork unitOfWork) =>
            {
                if (!await antiforgery.IsRequestValidAsync(context))
                {
                    return FormExpired();
                }

                if (context.User.Identity?.IsAuthenticated == true)
                {
                    audit.Record(CurrentActor.From(context.User), AuditActions.SignedOut, target: null);
                    await unitOfWork.SaveChangesAsync(context.RequestAborted);
                }

                await signInManager.SignOutAsync();
                return Results.LocalRedirect(ReturnUrls.IsLocal(returnUrl) ? returnUrl! : "/");
            })
            .DisableAntiforgery()
            .ExcludeFromDescription();

        return app;
    }

    // Also what a real user sees if the page sat open past the token's lifetime.
    private static IResult FormExpired() => Results.Text(
        "This form has expired or didn't come from this site. Go back, reload the page and try again.",
        statusCode: StatusCodes.Status400BadRequest);
}
