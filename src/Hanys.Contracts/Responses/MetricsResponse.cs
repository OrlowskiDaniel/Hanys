using Hanys.Contracts.Realtime;

namespace Hanys.Contracts.Responses;

/// <summary>
/// Current, sanitized infrastructure metrics: the same data the live dashboard shows. No image
/// names or versions, no Compose project names, only containers on the public allowlist.
/// </summary>
/// <param name="Status"><c>Starting</c>, <c>Healthy</c>, <c>Degraded</c> or <c>Unavailable</c>.
/// With no data, <see cref="Hosts"/> and <see cref="Containers"/> are empty.</param>
/// <param name="IsStale">True when Prometheus didn't answer recently and these are the last known values.</param>
/// <param name="DataAsOfUtc">When the values were read; null when there's no data.</param>
/// <param name="DataAgeSeconds">How old the values are; null when there's no data.</param>
public sealed record MetricsResponse(
    string Status,
    bool IsStale,
    DateTimeOffset? DataAsOfUtc,
    double? DataAgeSeconds,
    IReadOnlyList<HostMetricsUpdate> Hosts,
    IReadOnlyList<ContainerMetricsUpdate> Containers);
