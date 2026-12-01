namespace Hanys.Web.Security.Authentication;

public static class HanysClaimTypes
{
    /// <summary>The signed-in user's GitHub numeric id, checked against the allowlist on every request.</summary>
    public const string GitHubUserId = "urn:hanys:github_user_id";
}
