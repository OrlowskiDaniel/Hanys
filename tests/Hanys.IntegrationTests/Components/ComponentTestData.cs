using Hanys.Application.Common;
using Hanys.Application.Features.Metrics;
using Hanys.Contracts.Realtime;
using Hanys.Contracts.Requests;
using Hanys.Contracts.Responses;
using Hanys.Web.Realtime;

namespace Hanys.IntegrationTests.Components;

internal static class ComponentTestData
{
    public static readonly DateTimeOffset Now = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

    public static MonitoringUpdate Healthy(double cpu = 42.5, params ContainerMetricsUpdate[] containers) => new(
        "Healthy", false, Now, 0,
        [new HostMetricsUpdate("docker-host", cpu,
            new ResourceUsageResponse(4L << 30, 16L << 30, 25),
            new ResourceUsageResponse(100L << 30, 500L << 30, 20),
            UptimeSeconds: 3 * 86400 + 4 * 3600)],
        containers, Now);

    public static MonitoringUpdate Empty(string status) => new(status, false, null, null, [], [], Now);

    public static ContainerMetricsUpdate Container(string name, string health = "Healthy", bool running = true) =>
        new(name, name, running, health, 0.25, 64L << 20, null, 3600);

    public static MetricSnapshotResponse Point(DateTimeOffset at, double cpu) => new(
        at, cpu, new ResourceUsageResponse(4, 16, 25), new ResourceUsageResponse(1, 2, 50), 100);
}

/// <summary>A live update source the test controls.</summary>
internal sealed class FakeLiveMonitoringUpdates : ILiveMonitoringUpdates
{
    private readonly List<Func<MonitoringUpdate, Task>> _subscribers = [];

    public MonitoringUpdate Current { get; set; } = ComponentTestData.Empty("Starting");

    public int SubscriberCount => _subscribers.Count;

    public MonitoringUpdate GetCurrent() => Current;

    public IDisposable Subscribe(Func<MonitoringUpdate, Task> onUpdate)
    {
        _subscribers.Add(onUpdate);
        return new Unsubscriber(() => _subscribers.Remove(onUpdate));
    }

    public async Task PublishAsync(MonitoringUpdate update)
    {
        Current = update;
        foreach (var subscriber in _subscribers.ToList())
        {
            await subscriber(update);
        }
    }

    private sealed class Unsubscriber(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }
}

/// <summary>History the test controls, recording what was asked for.</summary>
internal sealed class FakeMetricQueries : IMetricQueries
{
    public Func<string, MetricHistoryRequest, Task<Result<MetricHistoryResponse>>> History { get; set; } =
        (slug, request) => Task.FromResult(Result<MetricHistoryResponse>.Success(
            new MetricHistoryResponse(slug, request.From!.Value, request.To!.Value, [])));

    public List<(string Slug, MetricHistoryRequest Request)> Calls { get; } = [];

    public Task<Result<MetricHistoryResponse>> GetHistoryAsync(string nodeSlug, MetricHistoryRequest request, CancellationToken cancellationToken = default)
    {
        Calls.Add((nodeSlug, request));
        return History(nodeSlug, request);
    }

    public Task<Result<MetricSnapshotResponse>> GetLatestAsync(string nodeSlug, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public void Returns(params MetricSnapshotResponse[] points) =>
        History = (slug, request) => Task.FromResult(Result<MetricHistoryResponse>.Success(
            new MetricHistoryResponse(slug, request.From!.Value, request.To!.Value, points)));
}
