using Hanys.Application.Features.Monitoring;
using Hanys.Web.Health;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Hanys.IntegrationTests.Health;

/// <summary>
/// A Prometheus outage is an external failure the site survives: /health/ready must report it as
/// Degraded (still HTTP 200) and never Unhealthy, or the orchestrator would restart a working app.
/// </summary>
public sealed class MonitoringHealthCheckTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero));
    private readonly MonitoringState _state;

    public MonitoringHealthCheckTests() =>
        _state = new MonitoringState(Options.Create(new MonitoringPollingOptions { StaleAfter = TimeSpan.FromMinutes(1) }), _time);

    private static MonitoringSnapshot Snapshot() => new([], [], DateTimeOffset.UtcNow);

    private async Task<HealthCheckResult> CheckAsync() =>
        await new MonitoringHealthCheck(_state).CheckHealthAsync(new HealthCheckContext());

    [Fact]
    public async Task Before_the_first_poll_it_is_degraded_not_unhealthy()
    {
        var result = await CheckAsync();

        Assert.Equal(HealthStatus.Degraded, result.Status);
        Assert.Equal("Starting", result.Data["state"]);
    }

    [Fact]
    public async Task Current_metrics_are_healthy()
    {
        _state.RecordSuccess(Snapshot());

        var result = await CheckAsync();

        Assert.Equal(HealthStatus.Healthy, result.Status);
        Assert.True(result.Data.ContainsKey("lastSuccessAtUtc"));
    }

    [Fact]
    public async Task One_failed_poll_is_degraded_and_counted()
    {
        _state.RecordSuccess(Snapshot());
        _state.RecordFailure("monitoring.unavailable");

        var result = await CheckAsync();

        Assert.Equal(HealthStatus.Degraded, result.Status);
        Assert.Equal(1, result.Data["consecutiveFailures"]);
    }

    [Fact]
    public async Task A_long_prometheus_outage_is_still_only_degraded()
    {
        _state.RecordSuccess(Snapshot());
        _time.Advance(TimeSpan.FromMinutes(30));
        for (var i = 0; i < 20; i++)
        {
            _state.RecordFailure("monitoring.unavailable");
        }

        var result = await CheckAsync();

        Assert.Equal(HealthStatus.Degraded, result.Status);
        Assert.Equal("Unavailable", result.Data["state"]);
    }

    [Fact]
    public async Task Failing_to_store_history_is_reported_even_when_metrics_are_current()
    {
        _state.RecordSuccess(Snapshot());
        _state.RecordPersistResult(succeeded: false);

        var result = await CheckAsync();

        Assert.Equal(HealthStatus.Degraded, result.Status);
        Assert.Equal(true, result.Data["persistenceFailing"]);
    }

    [Fact]
    public async Task The_report_contains_no_error_text_or_addresses()
    {
        _state.RecordSuccess(Snapshot());
        _state.RecordFailure("monitoring.unavailable");

        var result = await CheckAsync();

        Assert.Null(result.Exception);
        Assert.Equal(["consecutiveFailures", "lastSuccessAtUtc", "persistenceFailing", "state"], result.Data.Keys.Order(StringComparer.Ordinal));
    }
}
