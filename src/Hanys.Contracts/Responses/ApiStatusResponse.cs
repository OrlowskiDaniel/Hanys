namespace Hanys.Contracts.Responses;

/// <summary>
/// A summary of the site and homelab, cheap enough to poll: it's built from memory and never
/// waits on the database, Prometheus or GitHub.
/// </summary>
/// <param name="Status"><c>Healthy</c> when monitoring and every public service are healthy,
/// <c>Starting</c> just after start-up, otherwise <c>Degraded</c>. The API itself is answering
/// whenever this is returned.</param>
public sealed record ApiStatusResponse(
    string Status,
    MonitoringStatusSummary Monitoring,
    ServicesStatusSummary Services,
    RepositorySyncSummary Repositories);

/// <param name="Status"><c>Starting</c>, <c>Healthy</c>, <c>Degraded</c> or <c>Unavailable</c>.</param>
/// <param name="IsStale">True when Prometheus didn't answer recently and the last known values are shown.</param>
/// <param name="DataAsOfUtc">When the metrics were read; null when there's no data.</param>
public sealed record MonitoringStatusSummary(string Status, bool IsStale, DateTimeOffset? DataAsOfUtc);

/// <param name="Status"><c>Healthy</c>, <c>Degraded</c>, <c>Unavailable</c> or <c>Unknown</c>, live.</param>
/// <param name="Counts">Public nodes by status.</param>
public sealed record ServicesStatusSummary(string Status, ServiceStatusCounts Counts);

/// <param name="Status"><c>Disabled</c>, <c>Idle</c> or <c>Running</c>.</param>
/// <param name="LastSucceededAtUtc">The last successful sync since the app started; null before it.</param>
public sealed record RepositorySyncSummary(string Status, DateTimeOffset? LastSucceededAtUtc);
