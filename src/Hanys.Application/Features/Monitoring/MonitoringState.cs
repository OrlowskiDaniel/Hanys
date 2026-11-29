using Hanys.Application.Interfaces.Monitoring;
using Microsoft.Extensions.Options;

namespace Hanys.Application.Features.Monitoring;

/// <summary>The latest successful poll: what dashboards show.</summary>
public sealed record MonitoringSnapshot(
    IReadOnlyList<HostMetrics> Hosts,
    IReadOnlyList<ContainerMetrics> Containers,
    DateTimeOffset PolledAtUtc);

public enum MonitoringHealth
{
    /// <summary>No poll has finished yet.</summary>
    Starting,

    /// <summary>The last poll succeeded, and recently.</summary>
    Healthy,

    /// <summary>The last poll failed, but the last good snapshot is still recent.</summary>
    Degraded,

    /// <summary>No successful poll within StaleAfter, whether polls are failing or not finishing.
    /// Any data shown is out of date.</summary>
    Unavailable
}

/// <param name="ConsecutiveFailures">Polls failed in a row; 0 after a success.</param>
/// <param name="LastErrorCode">A stable code such as <c>monitoring.unavailable</c>. Never an internal address.</param>
/// <param name="PersistenceFailing">The last attempt to store history failed (live data is unaffected).</param>
public sealed record MonitoringStatus(
    MonitoringHealth Health,
    DateTimeOffset? LastSuccessAtUtc,
    DateTimeOffset? LastAttemptAtUtc,
    int ConsecutiveFailures,
    string? LastErrorCode,
    bool PersistenceFailing);

/// <summary>
/// Thread-safe holder for the latest monitoring snapshot and the poller's health. A singleton:
/// the background poller writes it, and dashboards and health checks read it, so reads never
/// wait on Prometheus.
/// </summary>
/// <remarks>The <c>Record*</c> methods are for the monitoring poller and its background loop only.</remarks>
public sealed class MonitoringState(IOptions<MonitoringPollingOptions> options, TimeProvider timeProvider)
{
    private readonly Lock _gate = new();
    private MonitoringSnapshot? _snapshot;
    private DateTimeOffset? _lastAttemptAt;
    private DateTimeOffset? _lastSuccessAt;
    private DateTimeOffset? _lastPersistedAt;
    private int _consecutiveFailures;
    private string? _lastErrorCode;
    private bool _persistenceFailing;
    private long _version;
    private TaskCompletionSource _changed = NewSignal();

    /// <summary>Increases every time a poll finishes, successfully or not.</summary>
    public long Version
    {
        get { lock (_gate) { return _version; } }
    }

    /// <summary>
    /// Waits until a poll finishes after <paramref name="knownVersion"/>, or until
    /// <paramref name="timeout"/> passes. Lets readers such as the SignalR broadcaster react the
    /// moment new data arrives, without polling the state themselves.
    /// </summary>
    /// <returns>True when the state changed; false when the timeout passed first.</returns>
    public async Task<bool> WaitForChangeAsync(long knownVersion, TimeSpan timeout, CancellationToken cancellationToken)
    {
        Task changed;
        lock (_gate)
        {
            if (_version != knownVersion)
            {
                return true;
            }

            changed = _changed.Task;
        }

        try
        {
            await changed.WaitAsync(timeout, timeProvider, cancellationToken);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    /// <summary>The last good snapshot. Kept while Prometheus is down, so callers can show
    /// "last updated N minutes ago" instead of nothing; check <see cref="GetStatus"/> for freshness.</summary>
    public MonitoringSnapshot? LatestSnapshot
    {
        get { lock (_gate) { return _snapshot; } }
    }

    public int ConsecutiveFailures
    {
        get { lock (_gate) { return _consecutiveFailures; } }
    }

    public MonitoringStatus GetStatus()
    {
        lock (_gate)
        {
            // Judged by how old the last success is, not just by whether a failure has been
            // recorded: a poll that is slow to fail (or stuck) must not keep reporting Healthy
            // while the data quietly ages.
            var now = timeProvider.GetUtcNow();
            var recent = _lastSuccessAt is { } success && now - success <= options.Value.StaleAfter;
            var health = (_lastAttemptAt, recent, _consecutiveFailures) switch
            {
                (null, _, _) => MonitoringHealth.Starting,
                (_, true, 0) => MonitoringHealth.Healthy,
                (_, true, _) => MonitoringHealth.Degraded,
                _ => MonitoringHealth.Unavailable
            };

            return new MonitoringStatus(
                health, _lastSuccessAt, _lastAttemptAt, _consecutiveFailures, _lastErrorCode, _persistenceFailing);
        }
    }

    public void RecordSuccess(MonitoringSnapshot snapshot)
    {
        lock (_gate)
        {
            _snapshot = snapshot;
            _lastAttemptAt = _lastSuccessAt = timeProvider.GetUtcNow();
            _consecutiveFailures = 0;
            _lastErrorCode = null;
            SignalChange();
        }
    }

    /// <returns>The number of consecutive failures, including this one.</returns>
    public int RecordFailure(string errorCode)
    {
        lock (_gate)
        {
            _lastAttemptAt = timeProvider.GetUtcNow();
            _lastErrorCode = errorCode;
            SignalChange();
            return ++_consecutiveFailures;
        }
    }

    public bool IsPersistDue()
    {
        lock (_gate)
        {
            return _lastPersistedAt is not { } last || timeProvider.GetUtcNow() - last >= options.Value.PersistInterval;
        }
    }

    public void RecordPersistResult(bool succeeded)
    {
        lock (_gate)
        {
            _persistenceFailing = !succeeded;
            if (succeeded)
            {
                _lastPersistedAt = timeProvider.GetUtcNow();
            }
        }
    }

    // Called under _gate. Completes the current waiters and arms a fresh signal for the next change.
    private void SignalChange()
    {
        _version++;
        var previous = _changed;
        _changed = NewSignal();
        previous.TrySetResult();
    }

    // RunContinuationsAsynchronously: waiters must not resume inside the lock, on the poller's thread.
    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
