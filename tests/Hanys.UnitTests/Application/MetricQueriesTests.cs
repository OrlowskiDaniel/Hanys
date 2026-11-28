using Hanys.Application.Common;
using Hanys.Application.Features.Metrics;
using Hanys.Contracts.Requests;
using Hanys.Domain.Entities;
using Hanys.Domain.ValueObjects;
using Microsoft.Extensions.Time.Testing;

namespace Hanys.UnitTests.Application;

public sealed class MetricQueriesTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    private readonly InMemoryServiceNodeRepository _nodes = new();
    private readonly InMemoryServerMetricRepository _metrics = new();
    private readonly MetricQueries _queries;
    private readonly ServiceNode _node;

    public MetricQueriesTests()
    {
        _queries = new MetricQueries(_nodes, _metrics, new FakeTimeProvider(Now));
        _node = ServiceNode.Create("Home server", Slug.Create("home-server"), null, Now);
        _nodes.Add(_node);
    }

    private void Record(DateTimeOffset at, double cpu = 10) =>
        _metrics.Add(ServerMetric.Record(
            _node.Id, at, Percentage.Create(cpu),
            ResourceUsage.Create(25, 100), ResourceUsage.Create(50, 200), TimeSpan.FromSeconds(90)));

    [Fact]
    public async Task Latest_returns_the_newest_snapshot()
    {
        Record(Now.AddMinutes(-2), cpu: 10);
        Record(Now.AddMinutes(-1), cpu: 20);

        var result = await _queries.GetLatestAsync("home-server");

        Assert.Equal(20, result.Value.CpuUsagePercent);
        Assert.Equal(25, result.Value.Memory.UsedPercent);
        Assert.Equal(25, result.Value.Disk.UsedPercent);
        Assert.Equal(90, result.Value.UptimeSeconds);
    }

    [Fact]
    public async Task Latest_without_metrics_is_not_found()
    {
        var result = await _queries.GetLatestAsync("home-server");

        Assert.Equal("metrics.not_found", result.Error!.Code);
    }

    [Theory]
    [InlineData("unknown-node")]
    [InlineData("Bad Slug!")]
    public async Task Latest_for_unknown_or_malformed_node_is_not_found(string slug) =>
        Assert.Equal("service_node.not_found", (await _queries.GetLatestAsync(slug)).Error!.Code);

    [Fact]
    public async Task History_defaults_to_the_last_hour()
    {
        Record(Now.AddMinutes(-90));
        Record(Now.AddMinutes(-30));

        var result = await _queries.GetHistoryAsync("home-server", new MetricHistoryRequest());

        Assert.Equal(Now.AddHours(-1), result.Value.FromUtc);
        Assert.Equal(Now, result.Value.ToUtc);
        Assert.Equal(Now.AddMinutes(-30), Assert.Single(result.Value.Points).RecordedAtUtc);
    }

    [Fact]
    public async Task History_normalizes_the_window_to_utc()
    {
        var localTo = Now.ToOffset(TimeSpan.FromHours(2));

        var result = await _queries.GetHistoryAsync("home-server", new MetricHistoryRequest(To: localTo));

        Assert.Equal(TimeSpan.Zero, result.Value.ToUtc.Offset);
        Assert.Equal(TimeSpan.Zero, _metrics.RangeQueries.Single().To.Offset);
    }

    [Fact]
    public async Task History_rejects_an_empty_or_inverted_window()
    {
        var result = await _queries.GetHistoryAsync("home-server", new MetricHistoryRequest(Now, Now));

        Assert.Equal(ErrorType.Validation, result.Error!.Type);
        Assert.Equal(["from"], result.Error.Fields!.Keys);
    }

    [Fact]
    public async Task History_rejects_windows_over_the_maximum()
    {
        var result = await _queries.GetHistoryAsync(
            "home-server", new MetricHistoryRequest(Now - MetricQueries.MaxHistoryWindow - TimeSpan.FromSeconds(1), Now));

        Assert.Equal(["to"], result.Error!.Fields!.Keys);
        Assert.Empty(_metrics.RangeQueries);
    }

    [Fact]
    public async Task History_for_unknown_node_is_not_found() =>
        Assert.Equal(ErrorType.NotFound,
            (await _queries.GetHistoryAsync("nope", new MetricHistoryRequest())).Error!.Type);
}
