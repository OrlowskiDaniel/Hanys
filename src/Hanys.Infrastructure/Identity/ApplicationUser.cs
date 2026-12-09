using Microsoft.AspNetCore.Identity;

namespace Hanys.Infrastructure.Identity;

/// <summary>
/// An account that can sign in to the admin area. Accounts are only ever created from a GitHub
/// sign-in by an allowlisted GitHub user; there is no registration and no password.
/// </summary>
public sealed class ApplicationUser : IdentityUser<Guid>
{
    /// <summary>
    /// GitHub's numeric user id. Unlike the login name it never changes, so access is decided on
    /// this. The login name is kept in <see cref="IdentityUser{TKey}.UserName"/> for display.
    /// </summary>
    public long GitHubUserId { get; set; }
}
