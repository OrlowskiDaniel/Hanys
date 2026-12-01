using Hanys.Domain.Entities;
using Hanys.Domain.Enums;

namespace Hanys.Application.Features.GitHubSync;

/// <summary>What one synchronization run did.</summary>
/// <param name="Outcome">Null when the run was skipped because GitHub isn't configured.</param>
/// <param name="PendingStatistics">Repositories whose activity GitHub was still computing; worth
/// a quick follow-up run.</param>
/// <param name="RetryAtUtc">When GitHub's rate limit resets, if the run hit it.</param>
public sealed record GitHubSyncResult(
    RepositorySyncOutcome? Outcome,
    RepositorySyncCounts Counts,
    string? ErrorCode,
    int PendingStatistics,
    DateTimeOffset? RetryAtUtc,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset FinishedAtUtc)
{
    public bool Skipped => Outcome is null;

    public bool RateLimited => ErrorCode == "github.rate_limited";
}

/// <summary>Point-in-time view of <see cref="GitHubSyncState"/>.</summary>
public sealed record GitHubSyncSnapshot(
    bool IsRunning,
    DateTimeOffset? RunningSinceUtc,
    GitHubSyncResult? LastResult,
    DateTimeOffset? LastSucceededAtUtc,
    DateTimeOffset? NextRunAtUtc,
    int ConsecutiveFailures);

/// <summary>
/// Live synchronization status (singleton): whether a run is in progress, how the last one went
/// and when the next is due. The run history itself is stored in the database; this holds what
/// only the running process knows. Thread-safe.
/// </summary>
public sealed class GitHubSyncState
{
    private readonly Lock _gate = new();
    private DateTimeOffset? _runningSince;
    private GitHubSyncResult? _lastResult;
    private DateTimeOffset? _lastSucceeded;
    private DateTimeOffset? _nextRun;
    private int _consecutiveFailures;

    public int ConsecutiveFailures
    {
        get { lock (_gate) { return _consecutiveFailures; } }
    }

    public GitHubSyncSnapshot Snapshot()
    {
        lock (_gate)
        {
            return new GitHubSyncSnapshot(
                _runningSince is not null, _runningSince, _lastResult, _lastSucceeded, _nextRun, _consecutiveFailures);
        }
    }

    public void MarkStarted(DateTimeOffset nowUtc)
    {
        lock (_gate)
        {
            _runningSince = nowUtc;
            _nextRun = null;
        }
    }

    public void MarkFinished(GitHubSyncResult result)
    {
        lock (_gate)
        {
            _runningSince = null;
            _lastResult = result;

            if (result.Outcome == RepositorySyncOutcome.Failed)
            {
                _consecutiveFailures++;
            }
            else if (!result.Skipped)
            {
                // A partial run still refreshed the list, so it ends a failure streak.
                _consecutiveFailures = 0;
                _lastSucceeded = result.FinishedAtUtc;
            }
        }
    }

    /// <summary>The run threw (a bug, or the database is down). Nothing is known about its effect.</summary>
    public void MarkCrashed()
    {
        lock (_gate)
        {
            _runningSince = null;
            _consecutiveFailures++;
        }
    }

    public void ScheduleNext(DateTimeOffset atUtc)
    {
        lock (_gate)
        {
            _nextRun = atUtc;
        }
    }
}
