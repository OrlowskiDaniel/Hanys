namespace Hanys.Web.Security.Authentication;

/// <summary>
/// Who may use the admin area. GitHub sign-in is open to anyone with a GitHub account, so this
/// allowlist is the actual access control: only these GitHub users get an account and the
/// Admin role. Removing an id here signs that user out on their next request.
/// </summary>
public sealed class AdminAccessOptions
{
    public const string SectionName = "Admin";

    /// <summary>
    /// GitHub numeric user ids (not login names, which can be renamed and then re-registered by
    /// someone else). Find yours at <c>https://api.github.com/users/&lt;login&gt;</c>.
    /// </summary>
    public List<long> GitHubUserIds { get; set; } = [];

    public bool IsAllowed(long gitHubUserId) => GitHubUserIds.Contains(gitHubUserId);

    public IEnumerable<string> Validate()
    {
        foreach (var id in GitHubUserIds.Where(id => id <= 0))
        {
            yield return $"{SectionName}:{nameof(GitHubUserIds)} has an invalid GitHub user id: {id}.";
        }
    }
}
