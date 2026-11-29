using Hanys.Application.Features.Monitoring;
using Hanys.Domain.ValueObjects;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Hanys.UnitTests.Application;

public sealed class MonitoringPollerTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _time = new(Start);
    private readonly FakeMonitoringService _monitoring = new();
    private readonly InMemoryServiceNodeRepository _nodes = new();
    private readonly InMemoryServerMetricRepository _metrics = new();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly FakeLogger<MonitoringPoller> _logger = new();
    private readonly MonitoringPollingOptions _options = new();
    private readonly MonitoringState _state;

    public MonitoringPollerTests() => _state = new MonitoringState(Options.Create(_options), _time);

    private MonitoringPoller Poller() =>
        new(_monitoring, _state, _nodes, _metrics, _unitOfWork, Options.Create(_options), _time, _logger);

    private Task<bool> PollAsync() => Poller().PollAsync(CancellationToken.None);

    private IReadOnlyList<FakeLogRecord> Logs(LogLevel level) =>
        _logger.Collector.GetSnapshot().Where(record => record.Level == level).ToList();

    [Fact]
    public async Task A_successful_poll_publishes_a_snapshot()
    {
        _monitoring.ReturnHost(FakeMonitoringService.Host(Start));

        Assert.True(await PollAsync());

        var snapshot = Assert.IsType<MonitoringSnapshot>(_state.LatestSnapshot);
        Assert.Equal("docker-host", Assert.Single(snapshot.Hosts).Host);
        Assert.Equal(MonitoringHealth.Healthy, _state.GetStatus().Health);
    }

    [Fact]
    public async Task A_failed_poll_keeps_the_previous_snapshot()
    {
        _monitoring.ReturnHost(FakeMonitoringService.Host(Start));
        await PollAsync();
        var previous = _state.LatestSnapshot;

        _monitoring.GoDown();

        Assert.False(await PollAsync());
        Assert.Same(previous, _state.LatestSnapshot);
        Assert.Equal(1, _state.ConsecutiveFailures);
    }

    [Fact]
    public async Task A_half_failed_poll_keeps_the_previous_complete_snapshot()
    {
        _monitoring.ReturnHost(FakeMonitoringService.Host(Start));
        await PollAsync();
        var previous = _state.LatestSnapshot;

        // Host metrics answer, container metrics don't: publishing would mix fresh and missing data.
        _monitoring.ReturnHost(FakeMonitoringService.Host(Start.AddSeconds(15), cpu: 99));
        _monitoring.Containers = FakeMonitoringService.Down;

        Assert.False(await PollAsync());
        Assert.Same(previous, _state.LatestSnapshot);
        Assert.Single(_metrics.Items); // Nothing stored from the half-failed poll either.
    }

    [Fact]
    public async Task An_outage_is_logged_once_and_the_recovery_once()
    {
        _monitoring.GoDown();
        for (var i = 0; i < 5; i++)
        {
            await PollAsync();
        }

        _monitoring.ReturnHost(FakeMonitoringService.Host(Start));
        await PollAsync();

        Assert.Single(Logs(LogLevel.Warning));
        var recovery = Assert.Single(Logs(LogLevel.Information), record => record.Message.Contains("recovered"));
        Assert.Contains("5 failed polls", recovery.Message);
    }

    [Fact]
    public async Task Host_metrics_are_stored_and_the_host_registered_once()
    {
        _monitoring.ReturnHost(FakeMonitoringService.Host(Start));
        await PollAsync();

        _time.Advance(_options.PersistInterval);
        _monitoring.ReturnHost(FakeMonitoringService.Host(_time.GetUtcNow(), cpu: 40));
        await PollAsync();

        var node = Assert.Single(_nodes.Items);
        Assert.Equal(Slug.Create("docker-host"), node.Slug);
        Assert.Equal([12.5, 40], _metrics.Items.Select(metric => metric.CpuUsage.Value));
        Assert.All(_metrics.Items, metric => Assert.Equal(node.Id, metric.ServiceNodeId));
    }

    [Fact]
    public async Task Metrics_are_stored_at_most_once_per_persist_interval()
    {
        _monitoring.ReturnHost(FakeMonitoringService.Host(Start));

        await PollAsync();
        _time.Advance(_options.Interval);
        await PollAsync();
        _time.Advance(_options.Interval);
        await PollAsync();

        Assert.Single(_metrics.Items);
    }

    [Fact]
    public async Task Incomplete_snapshots_are_not_stored()
    {
        // CPU is missing for about a minute after Prometheus starts.
        _monitoring.ReturnHost(FakeMonitoringService.Host(Start) with { CpuUsage = null });

        Assert.True(await PollAsync());

        Assert.Empty(_metrics.Items);
        Assert.NotNull(_state.LatestSnapshot); // Live data is still published.
    }

    [Fact]
    public async Task A_database_failure_does_not_break_live_monitoring()
    {
        _monitoring.ReturnHost(FakeMonitoringService.Host(Start));
        _unitOfWork.FailNextSaveWith = new InvalidOperationException("database is down");

        Assert.True(await PollAsync());

        var status = _state.GetStatus();
        Assert.Equal(MonitoringHealth.Healthy, status.Health);
        Assert.True(status.PersistenceFailing);
        Assert.Single(Logs(LogLevel.Error));

        // The next poll retries storing straight away, and clears the flag.
        await PollAsync();
        Assert.False(_state.GetStatus().PersistenceFailing);
    }

    [Fact]
    public async Task Persistence_can_be_switched_off()
    {
        _options.PersistMetrics = false;
        _monitoring.ReturnHost(FakeMonitoringService.Host(Start));

        await PollAsync();

        Assert.Empty(_metrics.Items);
        Assert.Empty(_nodes.Items);
    }

    [Fact]
    public async Task Cancellation_propagates_instead_of_counting_as_an_outage()
    {
        _monitoring.Throw = new OperationCanceledException();

        await Assert.ThrowsAsync<OperationCanceledException>(PollAsync);
        Assert.Equal(0, _state.ConsecutiveFailures);
    }

    [Theory]
    [InlineData("docker-host", "docker-host")]
    [InlineData("Docker Host_01", "docker-host-01")]
    [InlineData("  node.lan  ", "node-lan")]
    public void Host_names_become_slugs(string name, string expected) =>
        Assert.Equal(expected, MonitoringPoller.ToSlugText(name));

    [Fact]
    public async Task A_host_name_that_cannot_be_a_slug_is_skipped_with_a_warning()
    {
        _monitoring.ReturnHost(FakeMonitoringService.Host(Start, name: "???"));

        Assert.True(await PollAsync());

        Assert.Empty(_metrics.Items);
        Assert.Contains(Logs(LogLevel.Warning), record => record.Message.Contains("valid slug"));
    }
}
