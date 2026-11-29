using Hanys.Application.Common;
using Hanys.Application.Features.Monitoring;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Hanys.UnitTests.Application;

/// <summary>Fallback behaviour: what readers get while Prometheus is up, down, or down for long.</summary>
public sealed class LiveMonitoringQueriesTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _time = new(Start);
    private readonly MonitoringPollingOptions _options = new()
    {
        StaleAfter = TimeSpan.FromMinutes(1),
        MaxFallbackAge = TimeSpan.FromMinutes(15)
    };
    private readonly MonitoringState _state;
    private readonly LiveMonitoringQueries _queries;

    public LiveMonitoringQueriesTests()
    {
        _state = new MonitoringState(Options.Create(_options), _time);
        _queries = new LiveMonitoringQueries(_state, Options.Create(_options), _time);
    }

    private void Succeed() =>
        _state.RecordSuccess(new MonitoringSnapshot([FakeMonitoringService.Host(_time.GetUtcNow())], [], _time.GetUtcNow()));

    [Fact]
    public void Before_the_first_poll_there_is_nothing_to_fall_back_to()
    {
        var result = _queries.GetCurrent();

        Assert.Equal(ErrorType.Unavailable, result.Error!.Type);
        Assert.Equal("monitoring.starting", result.Error.Code);
    }

    [Fact]
    public void Fresh_data_is_not_stale()
    {
        Succeed();
        _time.Advance(TimeSpan.FromSeconds(5));

        var view = _queries.GetCurrent().Value;

        Assert.Equal(MonitoringHealth.Healthy, view.Health);
        Assert.False(view.IsStale);
        Assert.Equal(TimeSpan.FromSeconds(5), view.DataAge);
        Assert.Single(view.Hosts);
    }

    [Fact]
    public void While_prometheus_is_down_the_last_good_data_is_returned_as_stale()
    {
        Succeed();
        _time.Advance(TimeSpan.FromSeconds(30));
        _state.RecordFailure("monitoring.unavailable");

        var view = _queries.GetCurrent().Value;

        Assert.Equal(MonitoringHealth.Degraded, view.Health);
        Assert.True(view.IsStale);
        Assert.Equal(Start, view.DataAsOfUtc);
        Assert.Equal(TimeSpan.FromSeconds(30), view.DataAge);
    }

    [Fact]
    public void Fallback_continues_past_stale_after_but_flags_the_outage()
    {
        Succeed();
        _state.RecordFailure("monitoring.unavailable");
        _time.Advance(TimeSpan.FromMinutes(10));

        var view = _queries.GetCurrent().Value;

        Assert.Equal(MonitoringHealth.Unavailable, view.Health);
        Assert.True(view.IsStale);
        Assert.Equal(TimeSpan.FromMinutes(10), view.DataAge);
    }

    [Fact]
    public void Data_from_a_slow_or_stuck_poll_is_flagged_stale()
    {
        Succeed();
        _time.Advance(TimeSpan.FromSeconds(90)); // No poll result since: not a failure, just silence.

        var view = _queries.GetCurrent().Value;

        Assert.True(view.IsStale);
        Assert.Equal(MonitoringHealth.Unavailable, view.Health);
    }

    [Fact]
    public void Data_older_than_the_fallback_limit_is_not_served()
    {
        Succeed();
        _state.RecordFailure("monitoring.unavailable");
        _time.Advance(_options.MaxFallbackAge + TimeSpan.FromSeconds(1));

        var result = _queries.GetCurrent();

        Assert.Equal("monitoring.unavailable", result.Error!.Code);
    }

    [Fact]
    public void Failing_since_start_up_is_unavailable_not_starting()
    {
        _state.RecordFailure("monitoring.unavailable");

        Assert.Equal("monitoring.unavailable", _queries.GetCurrent().Error!.Code);
    }

    [Fact]
    public void A_recovered_poll_clears_the_stale_flag()
    {
        Succeed();
        _state.RecordFailure("monitoring.unavailable");
        _time.Advance(TimeSpan.FromMinutes(2));

        Succeed();

        var view = _queries.GetCurrent().Value;
        Assert.False(view.IsStale);
        Assert.Equal(TimeSpan.Zero, view.DataAge);
    }

    [Fact]
    public void Max_fallback_age_below_stale_after_is_rejected() =>
        Assert.Contains(
            new MonitoringPollingOptions { StaleAfter = TimeSpan.FromMinutes(5), MaxFallbackAge = TimeSpan.FromMinutes(1) }.Validate(),
            error => error.Contains("MaxFallbackAge"));
}
