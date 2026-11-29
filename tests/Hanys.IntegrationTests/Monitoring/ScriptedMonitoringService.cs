using Hanys.Application.Common;
using Hanys.Application.Interfaces.Monitoring;
using Hanys.Domain.ValueObjects;

namespace Hanys.IntegrationTests.Monitoring;

/// <summary>An IMonitoringService the test scripts: healthy, down, or throwing.</summary>
internal sealed class ScriptedMonitoringService : IMonitoringService
{
    private int _calls;

    public Func<int, HostMetrics?> Host { get; set; } = _ => null;

    public bool Down { get; set; }

    public Exception? Throw { get; set; }

    /// <summary>Host-metric calls so far: one per poll.</summary>
    public int Calls => Volatile.Read(ref _calls);

    public Task<Result<IReadOnlyList<HostMetrics>>> GetHostMetricsAsync(CancellationToken cancellationToken = default)
    {
        var call = Interlocked.Increment(ref _calls);
        if (Throw is { } exception)
        {
            throw exception;
        }

        if (Down)
        {
            return Task.FromResult<Result<IReadOnlyList<HostMetrics>>>(
                Error.Unavailable("monitoring.unavailable", "Metrics are unavailable."));
        }

        IReadOnlyList<HostMetrics> hosts = Host(call) is { } host ? [host] : [];
        return Task.FromResult(Result<IReadOnlyList<HostMetrics>>.Success(hosts));
    }

    public Task<Result<IReadOnlyList<ContainerMetrics>>> GetContainerMetricsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(Down
            ? Result<IReadOnlyList<ContainerMetrics>>.Failure(Error.Unavailable("monitoring.unavailable", "down"))
            : Result<IReadOnlyList<ContainerMetrics>>.Success([]));

    public static HostMetrics HostAt(DateTimeOffset at, double cpu) => new(
        "docker-host", at, Percentage.Create(cpu), ResourceUsage.Create(4L << 30, 16L << 30),
        ResourceUsage.Create(100L << 30, 500L << 30), TimeSpan.FromHours(5));
}
