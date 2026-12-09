using Hanys.Application.Features.Monitoring;
using Hanys.Application.Interfaces.Monitoring;
using Hanys.Contracts.Realtime;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Hanys.UnitTests.Application;

/// <summary>The sanitization boundary: what may and may not reach a browser.</summary>
public sealed class PublicMonitoringFeedTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _time = new(Start);
    private readonly MonitoringPollingOptions _polling = new();
    private readonly PublicMonitoringOptions _public = new() { Containers = ["Web", "db"] };
    private readonly MonitoringState _state;
    private readonly PublicMonitoringFeed _feed;

    public PublicMonitoringFeedTests()
    {
        _state = new MonitoringState(Options.Create(_polling), _time);
        _feed = new PublicMonitoringFeed(
            new LiveMonitoringQueries(_state, Options.Create(_polling), _time),
            _state,
            new StaticOptionsMonitor<PublicMonitoringOptions>(_public),
            _time);
    }

    private static ContainerMetrics Container(string name) => new(
        name, $"{name}:1.2.3", ComposeProject: "private-project", ComposeService: name, IsRunning: true,
        ContainerHealth.Healthy, 0.123456, 1000, null, TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(2), Start);

    private void Publish(params ContainerMetrics[] containers) =>
        _state.RecordSuccess(new MonitoringSnapshot([FakeMonitoringService.Host(Start, cpu: 12.3456)], containers, Start));

    [Fact]
    public void Only_allow_listed_containers_are_published()
    {
        Publish(Container("web"), Container("vaultwarden"), Container("DB"));

        var update = _feed.GetCurrent();

        Assert.Equal(["web", "DB"], update.Containers.Select(container => container.Name));
    }

    [Fact]
    public void An_empty_allow_list_publishes_no_containers()
    {
        _public.Containers.Clear();
        Publish(Container("web"));

        Assert.Empty(_feed.GetCurrent().Containers);
    }

    [Fact]
    public void Image_versions_and_compose_projects_are_never_published()
    {
        // The public DTO has no fields for them, so they can't leak by accident.
        var fields = typeof(ContainerMetricsUpdate).GetProperties().Select(property => property.Name).ToList();

        Assert.DoesNotContain("Image", fields);
        Assert.DoesNotContain("ComposeProject", fields);
    }

    [Fact]
    public void Values_are_mapped_and_rounded_for_display()
    {
        Publish(Container("web"));
        _time.Advance(TimeSpan.FromSeconds(3.14159));

        var update = _feed.GetCurrent();

        Assert.Equal("Healthy", update.Status);
        Assert.Equal(3.1, update.DataAgeSeconds);
        var host = Assert.Single(update.Hosts);
        Assert.Equal(12.35, host.CpuPercent);
        Assert.Equal(3 * 3600, host.UptimeSeconds);
        var web = Assert.Single(update.Containers);
        Assert.Equal("Healthy", web.Health);
        Assert.Equal(0.1235, web.CpuCores);
        Assert.Equal(300, web.UptimeSeconds);
        Assert.Equal("web", web.Service);
    }

    [Fact]
    public void Before_any_data_the_update_says_starting_with_empty_lists()
    {
        var update = _feed.GetCurrent();

        Assert.Equal("Starting", update.Status);
        Assert.Empty(update.Hosts);
        Assert.Empty(update.Containers);
        Assert.Null(update.DataAsOfUtc);
    }

    [Fact]
    public void Without_usable_data_the_update_says_unavailable_and_no_error_details()
    {
        _state.RecordFailure("monitoring.unavailable");

        var update = _feed.GetCurrent();

        Assert.Equal("Unavailable", update.Status);
        Assert.Empty(update.Hosts);
    }

    [Fact]
    public void Fallback_data_is_published_as_stale()
    {
        Publish(Container("web"));
        _time.Advance(TimeSpan.FromSeconds(20));
        _state.RecordFailure("monitoring.unavailable");

        var update = _feed.GetCurrent();

        Assert.Equal("Degraded", update.Status);
        Assert.True(update.IsStale);
        Assert.Single(update.Containers);
    }

    private sealed class StaticOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;

        public T Get(string? name) => value;

        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}

public sealed class MonitoringStateChangeSignalTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero));
    private readonly MonitoringState _state;

    public MonitoringStateChangeSignalTests() =>
        _state = new MonitoringState(Options.Create(new MonitoringPollingOptions()), _time);

    [Fact]
    public async Task Returns_at_once_when_the_state_already_moved_on()
    {
        var known = _state.Version;
        _state.RecordFailure("x");

        Assert.True(await _state.WaitForChangeAsync(known, TimeSpan.FromHours(1), CancellationToken.None));
    }

    [Fact]
    public async Task Wakes_up_when_a_poll_finishes()
    {
        var wait = _state.WaitForChangeAsync(_state.Version, TimeSpan.FromHours(1), CancellationToken.None);
        Assert.False(wait.IsCompleted);

        _state.RecordSuccess(new MonitoringSnapshot([], [], _time.GetUtcNow()));

        Assert.True(await wait.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task Returns_false_when_the_timeout_passes_first()
    {
        var wait = _state.WaitForChangeAsync(_state.Version, TimeSpan.FromSeconds(5), CancellationToken.None);

        _time.Advance(TimeSpan.FromSeconds(5));

        Assert.False(await wait.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task Cancellation_stops_the_wait()
    {
        using var cancellation = new CancellationTokenSource();
        var wait = _state.WaitForChangeAsync(_state.Version, TimeSpan.FromHours(1), cancellation.Token);

        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait);
    }
}
