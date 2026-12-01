using Hanys.Application.Common;

namespace Hanys.Application.Interfaces.GitHub;

/// <summary>
/// Read-only access to the configured GitHub account's public repositories. Implemented in
/// Infrastructure on top of the GitHub REST and GraphQL APIs.
/// </summary>
/// <remarks>
/// Methods never throw for GitHub problems. Failures come back as errors with fixed codes
/// (see <see cref="GitHubErrors"/>), never GitHub's raw error text, so they are safe to show.
/// Only cancellation of the caller's token ends a call with an exception.
/// </remarks>
public interface IGitHubService
{
    /// <summary>
    /// Every public repository the account owns, most recently pushed first. Forks and archived
    /// repositories are included and flagged, so the caller decides what to show.
    /// </summary>
    Task<Result<IReadOnlyList<GitHubRepository>>> GetPublicRepositoriesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Full names (<c>owner/name</c>) of the repositories pinned on the profile, in pinned order.
    /// Pinned items can include other people's repositories.
    /// </summary>
    /// <remarks>Only GitHub's GraphQL API exposes pins, and it requires a token. Without one this
    /// returns <see cref="GitHubErrors.PinnedNotSupported"/>.</remarks>
    Task<Result<IReadOnlyList<string>>> GetPinnedRepositoriesAsync(CancellationToken cancellationToken = default);

    /// <summary>Languages by share of code, largest first. Empty for an empty repository.</summary>
    Task<Result<IReadOnlyList<GitHubLanguageShare>>> GetLanguagesAsync(string repository, CancellationToken cancellationToken = default);

    /// <summary>The latest commits on the default branch, newest first. Empty for an empty repository.</summary>
    /// <param name="count">1 to 100.</param>
    Task<Result<IReadOnlyList<GitHubCommit>>> GetRecentCommitsAsync(string repository, int count = 10, CancellationToken cancellationToken = default);

    /// <summary>Commits per week for the last year, oldest week first.</summary>
    /// <remarks>GitHub computes these in the background. The first request for a repository
    /// returns <see cref="GitHubErrors.StatisticsPending"/>; ask again a few seconds later.</remarks>
    Task<Result<IReadOnlyList<GitHubWeeklyCommits>>> GetCommitActivityAsync(string repository, CancellationToken cancellationToken = default);

    /// <summary>False while <c>GitHub:Username</c> is empty; every call then returns
    /// <see cref="GitHubErrors.NotConfigured"/>.</summary>
    bool IsConfigured { get; }

    /// <summary>The most recent REST (core) rate limit GitHub reported, or null before the first call.</summary>
    GitHubRateLimit? CurrentRateLimit { get; }
}

/// <param name="Id">GitHub's numeric id: stable across renames, unlike the name.</param>
public sealed record GitHubRepository(
    long Id,
    string Name,
    string FullName,
    string? Description,
    Uri HtmlUrl,
    Uri? Homepage,
    string? PrimaryLanguage,
    IReadOnlyList<string> Topics,
    GitHubRepositoryStatistics Statistics,
    bool IsFork,
    bool IsArchived,
    string DefaultBranch,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    DateTimeOffset? PushedAtUtc);

/// <param name="OpenIssues">GitHub counts open pull requests as issues too.</param>
public sealed record GitHubRepositoryStatistics(int Stars, int Forks, int OpenIssues, int SizeKilobytes);

/// <param name="Percentage">0 to 100, rounded to one decimal place.</param>
public sealed record GitHubLanguageShare(string Name, long Bytes, double Percentage);

/// <param name="Message">The first line of the commit message only.</param>
/// <param name="AuthorLogin">The GitHub account, when the commit email is linked to one.</param>
public sealed record GitHubCommit(
    string Sha,
    string Message,
    string? AuthorName,
    string? AuthorLogin,
    DateTimeOffset CommittedAtUtc,
    Uri HtmlUrl);

/// <param name="WeekStart">The Sunday the week starts on (UTC), as GitHub reports it.</param>
public sealed record GitHubWeeklyCommits(DateOnly WeekStart, int Commits);

/// <param name="Resource">GitHub's rate-limit bucket, such as <c>core</c> or <c>graphql</c>.</param>
public sealed record GitHubRateLimit(string Resource, int Limit, int Remaining, DateTimeOffset ResetsAtUtc);

/// <summary>The fixed error codes <see cref="IGitHubService"/> returns.</summary>
public static class GitHubErrors
{
    public static readonly Error NotConfigured =
        Error.Unavailable("github.not_configured", "GitHub integration is not configured.");

    public static readonly Error Unauthorized =
        Error.Unavailable("github.unauthorized", "GitHub rejected the configured token.");

    public static readonly Error Forbidden =
        Error.Unavailable("github.forbidden", "GitHub refused access to this resource.");

    public static readonly Error NotFound =
        Error.NotFound("github.not_found", "The GitHub account or repository was not found.");

    public static readonly Error PinnedNotSupported =
        Error.Unavailable("github.pinned_not_supported", "Pinned repositories need a GitHub token.");

    public static readonly Error StatisticsPending =
        Error.Unavailable("github.statistics_pending", "GitHub is still computing these statistics. Try again shortly.");

    public static readonly Error Unavailable =
        Error.Unavailable("github.unavailable", "GitHub is temporarily unavailable.");

    public static Error RateLimited(DateTimeOffset retryAtUtc) =>
        Error.Unavailable("github.rate_limited", $"The GitHub API rate limit was reached. It resets at {retryAtUtc:u}.");
}
