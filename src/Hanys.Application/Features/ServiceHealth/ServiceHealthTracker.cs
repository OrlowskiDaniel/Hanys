using Hanys.Application.Common;
using Hanys.Application.Interfaces.Monitoring;
using Hanys.Domain.Enums;

namespace Hanys.Application.Features.ServiceHealth;

/// <summary>The latest known state of one service.</summary>
/// <param name="LastCode">The latest check's result code (see <see cref="ProbeResult.Code"/>).</param>
public sealed record ServiceHealthSnapshot(
    string Slug,
    ServiceStatus Status,
    DateTimeOffset? LastCheckedAtUtc,
    double? LastResponseMs,
    string? LastCode,
    int ConsecutiveFailures);

/// <summary>
/// Turns check results into a status, per service and independently of the others:
/// <list type="bullet">
/// <item>Answer within SlowAfter: <b>Healthy</b>.</item>
/// <item>Answer, but slow: <b>Degraded</b>.</item>
/// <item>No answer: counted. After FailureThreshold failures in a row: <b>Unavailable</b>.
/// Before that, the previous status stands, so a single dropped check doesn't flap.</item>
/// </list>
/// Also remembers which status was last stored, so a failed database write is retried.
/// </summary>
public sealed class ServiceHealthTracker(TimeProvider timeProvider)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly ChangeSignal _changes = new(timeProvider);

    public ServiceHealthTracker() : this(TimeProvider.System)
    {
    }

    /// <summary>Increases with every recorded check (status, response time or result).</summary>
    public long Version => _changes.Version;

    public Task<bool> WaitForChangeAsync(long knownVersion, TimeSpan timeout, CancellationToken cancellationToken) =>
        _changes.WaitForChangeAsync(knownVersion, timeout, cancellationToken);

    public IReadOnlyList<ServiceHealthSnapshot> GetAll()
    {
        lock (_gate)
        {
            return _entries.Values.Select(entry => entry.Snapshot).OrderBy(snapshot => snapshot.Slug, StringComparer.Ordinal).ToList();
        }
    }

    public ServiceHealthSnapshot? Get(string slug)
    {
        lock (_gate)
        {
            return _entries.TryGetValue(slug, out var entry) ? entry.Snapshot : null;
        }
    }

    /// <returns>The new snapshot, and the reason code when its status differs from what's stored.</returns>
    public (ServiceHealthSnapshot Snapshot, string? PendingReason) Record(
        MonitoredServiceDefinition service, ProbeResult result, DateTimeOffset checkedAtUtc)
    {
        try
        {
            return RecordCore(service, result, checkedAtUtc);
        }
        finally
        {
            _changes.Signal();
        }
    }

    private (ServiceHealthSnapshot Snapshot, string? PendingReason) RecordCore(
        MonitoredServiceDefinition service, ProbeResult result, DateTimeOffset checkedAtUtc)
    {
        lock (_gate)
        {
            var entry = _entries.TryGetValue(service.Slug, out var existing)
                ? existing
                : _entries[service.Slug] = new Entry(new ServiceHealthSnapshot(service.Slug, ServiceStatus.Unknown, null, null, null, 0));
            var previous = entry.Snapshot;

            var failures = result.Succeeded ? 0 : previous.ConsecutiveFailures + 1;
            var status = (result.Succeeded, failures >= service.FailureThreshold) switch
            {
                (true, _) when result.Duration > service.EffectiveSlowAfter => ServiceStatus.Degraded,
                (true, _) => ServiceStatus.Healthy,
                (false, true) => ServiceStatus.Unavailable,
                _ => previous.Status
            };
            var code = result.Succeeded && result.Duration > service.EffectiveSlowAfter ? "slow" : result.Code;

            entry.Snapshot = new ServiceHealthSnapshot(
                service.Slug, status, checkedAtUtc, Math.Round(result.Duration.TotalMilliseconds, 1), code, failures);
            if (status != previous.Status)
            {
                entry.PendingReason = code;
            }

            return (entry.Snapshot, status != entry.StoredStatus ? entry.PendingReason ?? code : null);
        }
    }

    /// <summary>The database now holds <paramref name="status"/> for this service.</summary>
    public void MarkStored(string slug, ServiceStatus status)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(slug, out var entry))
            {
                entry.StoredStatus = status;
                entry.PendingReason = null;
            }
        }
    }

    private sealed class Entry(ServiceHealthSnapshot snapshot)
    {
        public ServiceHealthSnapshot Snapshot { get; set; } = snapshot;

        /// <summary>Null until known: the first real status is always stored.</summary>
        public ServiceStatus? StoredStatus { get; set; }

        public string? PendingReason { get; set; }
    }
}
