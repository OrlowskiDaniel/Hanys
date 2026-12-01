using System.Globalization;
using System.Security.Claims;
using Hanys.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Hanys.Web.Security.Authentication;

/// <summary>Identity's usual claims (id, name, roles, security stamp) plus the GitHub user id.</summary>
internal sealed class HanysClaimsPrincipalFactory(
    UserManager<ApplicationUser> userManager,
    RoleManager<IdentityRole<Guid>> roleManager,
    IOptions<IdentityOptions> options)
    : UserClaimsPrincipalFactory<ApplicationUser, IdentityRole<Guid>>(userManager, roleManager, options)
{
    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(ApplicationUser user)
    {
        var identity = await base.GenerateClaimsAsync(user);
        identity.AddClaim(new Claim(HanysClaimTypes.GitHubUserId,
            user.GitHubUserId.ToString(CultureInfo.InvariantCulture), ClaimValueTypes.Integer64));
        return identity;
    }
}

internal static class AdminPrincipal
{
    /// <summary>True when the principal carries a GitHub id that is still on the allowlist.</summary>
    public static bool IsStillAllowed(this ClaimsPrincipal principal, AdminAccessOptions access) =>
        long.TryParse(principal.FindFirstValue(HanysClaimTypes.GitHubUserId), NumberStyles.None,
            CultureInfo.InvariantCulture, out var id)
        && access.IsAllowed(id);
}
