namespace Hanys.Contracts.Responses;

/// <summary>A public GitHub repository as last synchronized.</summary>
/// <param name="PinnedPosition">1-based position among the profile's pins; null when not pinned.</param>
/// <param name="OpenIssues">GitHub counts open pull requests as issues too.</param>
public sealed record RepositoryResponse(
    string Name,
    string FullName,
    string? Description,
    string Url,
    string? Homepage,
    string? PrimaryLanguage,
    IReadOnlyList<string> Topics,
    int Stars,
    int Forks,
    int OpenIssues,
    bool IsFork,
    bool IsArchived,
    int? PinnedPosition,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? PushedAtUtc,
    IReadOnlyList<RepositoryLanguageResponse> Languages,
    IReadOnlyList<RepositoryCommitResponse> RecentCommits,
    IReadOnlyList<WeeklyCommitsResponse> CommitActivity,
    DateTimeOffset LastSyncedAtUtc);

public sealed record RepositoryLanguageResponse(string Name, double Percentage);

public sealed record RepositoryCommitResponse(string Sha, string Message, string? Author, DateTimeOffset CommittedAtUtc, string Url);

public sealed record WeeklyCommitsResponse(DateOnly WeekStart, int Commits);
