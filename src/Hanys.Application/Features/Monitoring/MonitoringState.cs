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

    /// <summary>The last poll succeeded.</summary>
    Healthy,

    /// <summary>The last poll failed, but the last good snapshot is still recent.</summary>
    Degraded,

    /// <summary>No successful poll within StaleAfter. Any data shown is out of date.</summary>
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
            var now = timeProvider.GetUtcNow();
            var health = (_lastAttemptAt, _lastSuccessAt) switch
            {
                (null, _) => MonitoringHealth.Starting,
                _ when _consecutiveFailures == 0 => MonitoringHealth.Healthy,
                (_, { } success) when now - success <= options.Value.StaleAfter => MonitoringHealth.Degraded,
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
        }
    }

    /// <returns>The number of consecutive failures, including this one.</returns>
    public int RecordFailure(string errorCode)
    {
        lock (_gate)
        {
            _lastAttemptAt = timeProvider.GetUtcNow();
            _lastErrorCode = errorCode;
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
}
