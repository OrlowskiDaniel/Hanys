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
    private bool _schedulerActive;
    private bool _runRequested;
    private DateTimeOffset? _lastManualRequest;
    private TaskCompletionSource _runRequest = NewRunRequest();

    /// <summary>
    /// Minimum time between manual runs. Every run spends GitHub rate limit, and a run that has
    /// just finished has nothing new to find.
    /// </summary>
    public static readonly TimeSpan ManualRunCooldown = TimeSpan.FromMinutes(1);

    /// <summary>True while the background scheduler is running (sync enabled and configured).</summary>
    public bool IsSchedulerActive
    {
        get { lock (_gate) { return _schedulerActive; } }
    }

    /// <summary>A manual run was requested and hasn't started yet.</summary>
    public bool IsRunRequested
    {
        get { lock (_gate) { return _runRequested; } }
    }

    /// <summary>Completes when a manual run is requested. For the scheduler's wait between runs.</summary>
    public Task RunRequested
    {
        get { lock (_gate) { return _runRequest.Task; } }
    }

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

    public void MarkSchedulerActive(bool active)
    {
        lock (_gate)
        {
            _schedulerActive = active;
        }
    }

    /// <summary>
    /// Asks the scheduler to run now instead of at its next scheduled time. Runs still happen one
    /// at a time on the scheduler, so a request can never start a second, concurrent run.
    /// </summary>
    public ManualSyncRequest RequestRun(DateTimeOffset nowUtc)
    {
        lock (_gate)
        {
            if (!_schedulerActive)
            {
                return ManualSyncRequest.SchedulerNotRunning;
            }

            if (_runningSince is not null)
            {
                return ManualSyncRequest.AlreadyRunning;
            }

            if (_runRequested)
            {
                return ManualSyncRequest.AlreadyRequested;
            }

            if (_lastManualRequest is { } last && nowUtc - last < ManualRunCooldown)
            {
                return ManualSyncRequest.TooSoon;
            }

            _runRequested = true;
            _lastManualRequest = nowUtc;
            _runRequest.TrySetResult();
            return ManualSyncRequest.Accepted;
        }
    }

    /// <summary>For the scheduler, as a run starts: any pending request is now being served.</summary>
    public void ConsumeRunRequest()
    {
        lock (_gate)
        {
            _runRequested = false;
            if (_runRequest.Task.IsCompleted)
            {
                _runRequest = NewRunRequest();
            }
        }
    }

    private static TaskCompletionSource NewRunRequest() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void ScheduleNext(DateTimeOffset atUtc)
    {
        lock (_gate)
        {
            _nextRun = atUtc;
        }
    }
}

public enum ManualSyncRequest
{
    Accepted,

    /// <summary>Sync is disabled or GitHub isn't configured, so there's no scheduler to run it.</summary>
    SchedulerNotRunning,

    AlreadyRunning,

    AlreadyRequested,

    /// <summary>Within <see cref="GitHubSyncState.ManualRunCooldown"/> of the last manual request.</summary>
    TooSoon
}
