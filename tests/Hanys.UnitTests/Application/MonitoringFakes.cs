using Hanys.Application.Common;
using Hanys.Application.Interfaces.Monitoring;
using Hanys.Domain.ValueObjects;

namespace Hanys.UnitTests.Application;

/// <summary>An IMonitoringService whose answers the test controls.</summary>
internal sealed class FakeMonitoringService : IMonitoringService
{
    public static readonly Error Down = Error.Unavailable("monitoring.unavailable", "Metrics are unavailable.");

    public Result<IReadOnlyList<HostMetrics>> Hosts { get; set; } = Result<IReadOnlyList<HostMetrics>>.Success([]);

    public Result<IReadOnlyList<ContainerMetrics>> Containers { get; set; } = Result<IReadOnlyList<ContainerMetrics>>.Success([]);

    public Exception? Throw { get; set; }

    public int Calls { get; private set; }

    public void GoDown()
    {
        Hosts = Down;
        Containers = Down;
    }

    /// <summary>Prometheus is up again: one host, and containers answering too.</summary>
    public void ReturnHost(HostMetrics host)
    {
        Hosts = Result<IReadOnlyList<HostMetrics>>.Success([host]);
        Containers = Result<IReadOnlyList<ContainerMetrics>>.Success([]);
    }

    public Task<Result<IReadOnlyList<HostMetrics>>> GetHostMetricsAsync(CancellationToken cancellationToken = default)
    {
        Calls++;
        return Throw is { } exception ? Task.FromException<Result<IReadOnlyList<HostMetrics>>>(exception) : Task.FromResult(Hosts);
    }

    public Task<Result<IReadOnlyList<ContainerMetrics>>> GetContainerMetricsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(Containers);

    public static HostMetrics Host(DateTimeOffset at, string name = "docker-host", double cpu = 12.5) => new(
        name, at, Percentage.Create(cpu), ResourceUsage.Create(4, 16), ResourceUsage.Create(100, 500), TimeSpan.FromHours(3));
}
