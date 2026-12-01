using Hanys.Infrastructure.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;

namespace Hanys.Web.Security.Authentication;

public static class AuthorizationPolicies
{
    /// <summary>Signed in with the application cookie and in the Admin role.</summary>
    public const string Admin = "Admin";

    internal static void AddHanysPolicies(this AuthorizationBuilder authorization) =>
        authorization.AddPolicy(Admin, policy => policy
            .AddAuthenticationSchemes(IdentityConstants.ApplicationScheme)
            .RequireAuthenticatedUser()
            .RequireRole(HanysRoles.Admin));
}
