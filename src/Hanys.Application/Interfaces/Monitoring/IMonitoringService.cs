using Hanys.Application.Common;

namespace Hanys.Application.Interfaces.Monitoring;

/// <summary>
/// Current infrastructure metrics. Implemented in Infrastructure on top of Prometheus, so the
/// application never talks to the host, Docker or the Docker socket directly.
/// </summary>
/// <remarks>
/// Both methods return an empty list when Prometheus answers but has no data yet, and an
/// <see cref="ErrorType.Unavailable"/> error when Prometheus can't be reached.
/// </remarks>
public interface IMonitoringService
{
    /// <summary>One entry per monitored host (today: the Docker host).</summary>
    Task<Result<IReadOnlyList<HostMetrics>>> GetHostMetricsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Every container seen in the last 15 minutes, ordered by name. Stopped containers are
    /// included with <see cref="ContainerMetrics.IsRunning"/> false and no CPU or memory values.
    /// </summary>
    Task<Result<IReadOnlyList<ContainerMetrics>>> GetContainerMetricsAsync(CancellationToken cancellationToken = default);
}
