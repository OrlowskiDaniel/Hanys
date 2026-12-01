namespace Hanys.Contracts.Responses;

/// <param name="State"><c>Disabled</c>, <c>NotConfigured</c>, <c>Idle</c> or <c>Running</c>.</param>
/// <param name="LastRun">The most recent finished run, including ones from before a restart.</param>
/// <param name="NextRunAtUtc">Null while running, disabled or before the first run is scheduled.</param>
public sealed record GitHubSyncStatusResponse(
    string State,
    DateTimeOffset? RunningSinceUtc,
    GitHubSyncRunResponse? LastRun,
    DateTimeOffset? LastSucceededAtUtc,
    DateTimeOffset? NextRunAtUtc,
    int ConsecutiveFailures,
    int RepositoryCount);

/// <param name="Outcome"><c>Succeeded</c>, <c>Partial</c> or <c>Failed</c>.</param>
/// <param name="ErrorCode">A fixed code such as <c>github.rate_limited</c>; null on success.</param>
public sealed record GitHubSyncRunResponse(
    DateTimeOffset StartedAtUtc,
    DateTimeOffset FinishedAtUtc,
    string Outcome,
    int Added,
    int Updated,
    int Unchanged,
    int Removed,
    int DetailsRefreshed,
    string? ErrorCode,
    int? RateLimitRemaining);
