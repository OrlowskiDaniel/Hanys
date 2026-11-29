using Hanys.Contracts.Responses;

namespace Hanys.Contracts.Realtime;

/// <summary>
/// One push to dashboard clients. Public: it only carries sanitized data. There are no image
/// names or versions, no Compose project names, and only containers on the public allowlist.
/// </summary>
/// <param name="Status"><c>Starting</c>, <c>Healthy</c>, <c>Degraded</c> or <c>Unavailable</c>.
/// When <c>Unavailable</c> with no data, <see cref="Hosts"/> and <see cref="Containers"/> are empty.</param>
/// <param name="IsStale">True when Prometheus didn't answer recently and these are the last known
/// values. Show <see cref="DataAgeSeconds"/> ("last updated 3 minutes ago").</param>
/// <param name="DataAsOfUtc">When the values were read; null when there's no data.</param>
public sealed record MonitoringUpdate(
    string Status,
    bool IsStale,
    DateTimeOffset? DataAsOfUtc,
    double? DataAgeSeconds,
    IReadOnlyList<HostMetricsUpdate> Hosts,
    IReadOnlyList<ContainerMetricsUpdate> Containers,
    DateTimeOffset SentAtUtc);

/// <param name="CpuPercent">0-100; null for about a minute after Prometheus starts.</param>
public sealed record HostMetricsUpdate(
    string Host,
    double? CpuPercent,
    ResourceUsageResponse? Memory,
    ResourceUsageResponse? Disk,
    long? UptimeSeconds);

/// <param name="Health"><c>Healthy</c>, <c>Unhealthy</c>, <c>NoHealthCheck</c> or <c>Unknown</c>.</param>
/// <param name="CpuCores">1.0 is one full core, the same as <c>docker stats</c> showing 100%.</param>
public sealed record ContainerMetricsUpdate(
    string Name,
    string? Service,
    bool IsRunning,
    string Health,
    double? CpuCores,
    long? MemoryBytes,
    long? MemoryLimitBytes,
    long? UptimeSeconds);
