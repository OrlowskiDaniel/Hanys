using System.Globalization;
using System.Security.Claims;
using AspNet.Security.OAuth.GitHub;
using Hanys.Application.Features.Audit;
using Hanys.Application.Interfaces.Identity;
using Hanys.Application.Interfaces.Persistence;
using Hanys.Infrastructure.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Hanys.Web.Security.Authentication;

internal enum GitHubSignInResult
{
    /// <summary>Signed in with the application cookie.</summary>
    SignedIn,

    /// <summary>A real GitHub user, but not on the allowlist (or locked out).</summary>
    Denied,

    /// <summary>No usable GitHub login in the external cookie: expired, missing or malformed.</summary>
    Failed
}

/// <summary>
/// Finishes a GitHub sign-in. The GitHub handler has already verified the user and stored them
/// in the short-lived external cookie. Only allowlisted GitHub ids get past this point: their
/// account is created on first sign-in, put in the Admin role and signed in with a session
/// cookie. Nobody else gets an account, so strangers leave nothing in the database.
/// </summary>
internal sealed partial class GitHubSignIn(
    SignInManager<ApplicationUser> signInManager,
    UserManager<ApplicationUser> userManager,
    RoleManager<IdentityRole<Guid>> roleManager,
    IOptionsMonitor<AdminAccessOptions> access,
    AuditTrail audit,
    IUnitOfWork unitOfWork,
    ILogger<GitHubSignIn> logger)
{
    public const string ReturnUrlItem = "hanys.returnUrl";

    public sealed record Outcome(GitHubSignInResult Result, string RedirectTo);

    public async Task<Outcome> CompleteAsync()
    {
        var info = await signInManager.GetExternalLoginInfoAsync();
        if (info is null || info.LoginProvider != GitHubAuthenticationDefaults.AuthenticationScheme
            || !long.TryParse(info.ProviderKey, NumberStyles.None, CultureInfo.InvariantCulture, out var gitHubId)
            || gitHubId <= 0)
        {
            await signInManager.Context.SignOutAsync(IdentityConstants.ExternalScheme);
            LogNoExternalLogin(logger);
            return new(GitHubSignInResult.Failed, AccountPaths.LoginFailed);
        }

        var login = info.Principal.FindFirstValue(ClaimTypes.Name);
        if (!access.CurrentValue.IsAllowed(gitHubId))
        {
            await signInManager.Context.SignOutAsync(IdentityConstants.ExternalScheme);
            LogNotAllowlisted(logger, gitHubId, login);
            audit.Record(new Actor(null, login ?? $"github-{gitHubId}"), AuditActions.SignInDenied, $"github:{gitHubId}", "Not on the admin allowlist.");
            await unitOfWork.SaveChangesAsync();
            return new(GitHubSignInResult.Denied, AccountPaths.AccessDenied);
        }

        var user = await EnsureAdminAccountAsync(info, gitHubId, login);
        var result = await signInManager.ExternalLoginSignInAsync(
            info.LoginProvider, info.ProviderKey, isPersistent: false, bypassTwoFactor: true);
        if (!result.Succeeded)
        {
            await signInManager.Context.SignOutAsync(IdentityConstants.ExternalScheme);
            LogSignInRefused(logger, user.Id, result.IsLockedOut);
            return new(GitHubSignInResult.Denied, AccountPaths.AccessDenied);
        }

        LogSignedIn(logger, user.Id, gitHubId);
        audit.Record(new Actor(user.Id, user.UserName!), AuditActions.SignedIn, $"github:{gitHubId}");
        await unitOfWork.SaveChangesAsync();
        var returnUrl = info.AuthenticationProperties?.Items.TryGetValue(ReturnUrlItem, out var value) == true ? value : null;
        return new(GitHubSignInResult.SignedIn, ReturnUrls.Sanitize(returnUrl));
    }

    private async Task<ApplicationUser> EnsureAdminAccountAsync(ExternalLoginInfo info, long gitHubId, string? login)
    {
        var userName = IsUsableUserName(login) ? login! : $"github-{gitHubId}";
        var user = await userManager.FindByLoginAsync(info.LoginProvider, info.ProviderKey);
        if (user is null)
        {
            user = new ApplicationUser { UserName = userName, GitHubUserId = gitHubId };
            Check(await userManager.CreateAsync(user), "create the account");
            Check(await userManager.AddLoginAsync(user, info), "link the GitHub login");
        }
        else if (user.UserName != userName)
        {
            // Renamed on GitHub: keep the display name current. Access still keys on the id.
            Check(await userManager.SetUserNameAsync(user, userName), "update the user name");
        }

        if (!await roleManager.RoleExistsAsync(HanysRoles.Admin))
        {
            Check(await roleManager.CreateAsync(new IdentityRole<Guid>(HanysRoles.Admin)), "create the Admin role");
        }

        if (!await userManager.IsInRoleAsync(user, HanysRoles.Admin))
        {
            Check(await userManager.AddToRoleAsync(user, HanysRoles.Admin), "grant the Admin role");
        }

        return user;
    }

    // GitHub logins are letters, digits and hyphens, up to 39 characters.
    private static bool IsUsableUserName(string? login) =>
        !string.IsNullOrEmpty(login) && login.Length <= 39 && login.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');

    private static void Check(IdentityResult result, string action)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(
                $"Could not {action}: {string.Join(" ", result.Errors.Select(error => error.Code))}");
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "GitHub sign-in finished without a usable external login")]
    private static partial void LogNoExternalLogin(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Refused GitHub sign-in for user id {GitHubUserId} ({GitHubLogin}): not on the admin allowlist")]
    private static partial void LogNotAllowlisted(ILogger logger, long gitHubUserId, string? gitHubLogin);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Refused sign-in for account {UserId} (locked out: {LockedOut})")]
    private static partial void LogSignInRefused(ILogger logger, Guid userId, bool lockedOut);

    [LoggerMessage(Level = LogLevel.Information, Message = "Account {UserId} signed in with GitHub user id {GitHubUserId}")]
    private static partial void LogSignedIn(ILogger logger, Guid userId, long gitHubUserId);
}
