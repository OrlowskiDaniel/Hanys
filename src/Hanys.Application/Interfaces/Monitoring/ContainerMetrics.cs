namespace Hanys.Application.Interfaces.Monitoring;

/// <summary>A normalized snapshot of one Docker container. A null value isn't available.</summary>
/// <param name="CpuCores">CPU in cores over the last minute: 1.0 is one full core, the same scale
/// as <c>docker stats</c>, where 100% is one core. It can exceed 1.</param>
/// <param name="MemoryWorkingSetBytes">Usage minus reclaimable cache, as <c>docker stats</c> shows.</param>
/// <param name="MemoryLimitBytes">Null when the container has no memory limit.</param>
/// <param name="Uptime">Time since the container (re)started.</param>
/// <param name="LastSeenAgo">How long ago it was last seen running: seconds for a running
/// container, growing once it has stopped.</param>
public sealed record ContainerMetrics(
    string Name,
    string? Image,
    string? ComposeProject,
    string? ComposeService,
    bool IsRunning,
    ContainerHealth Health,
    double? CpuCores,
    long? MemoryWorkingSetBytes,
    long? MemoryLimitBytes,
    TimeSpan? Uptime,
    TimeSpan LastSeenAgo,
    DateTimeOffset CollectedAtUtc);

/// <summary>The result of the container's Docker health check.</summary>
public enum ContainerHealth
{
    /// <summary>No health information was reported.</summary>
    Unknown = 0,

    /// <summary>The container defines no health check.</summary>
    NoHealthCheck,

    Healthy,

    /// <summary>Failing, or still in its start period. Docker reports both the same way.</summary>
    Unhealthy
}
