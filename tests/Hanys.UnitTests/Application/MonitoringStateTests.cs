using Hanys.Application.Features.Monitoring;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Hanys.UnitTests.Application;

public sealed class PollScheduleTests
{
    private static readonly MonitoringPollingOptions Options = new()
    {
        Interval = TimeSpan.FromSeconds(15),
        MaxBackoff = TimeSpan.FromMinutes(2)
    };

    [Theory]
    [InlineData(0, 15)]
    [InlineData(1, 30)]
    [InlineData(2, 60)]
    [InlineData(3, 120)]
    [InlineData(4, 120)]
    [InlineData(10_000, 120)]
    public void Backs_off_exponentially_up_to_the_cap(int failures, int expectedSeconds) =>
        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), PollSchedule.NextDelay(failures, Options));

    [Fact]
    public void Never_polls_faster_than_the_interval() =>
        Assert.Equal(TimeSpan.FromSeconds(15), PollSchedule.NextDelay(5,
            new MonitoringPollingOptions { Interval = TimeSpan.FromSeconds(15), MaxBackoff = TimeSpan.FromSeconds(15) }));

    [Fact]
    public void Default_options_are_valid() => Assert.Empty(new MonitoringPollingOptions().Validate());

    [Fact]
    public void Inconsistent_options_report_every_problem() =>
        Assert.Equal(4, new MonitoringPollingOptions
        {
            Interval = TimeSpan.FromMilliseconds(10),
            MaxBackoff = TimeSpan.Zero,
            StaleAfter = TimeSpan.Zero,
            PersistInterval = TimeSpan.Zero
        }.Validate().Count());
}

public sealed class MonitoringStateTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _time = new(Start);
    private readonly MonitoringState _state;

    public MonitoringStateTests() => _state = new MonitoringState(
        Options.Create(new MonitoringPollingOptions { StaleAfter = TimeSpan.FromMinutes(1), PersistInterval = TimeSpan.FromMinutes(1) }),
        _time);

    private static MonitoringSnapshot Snapshot(DateTimeOffset at) => new([FakeMonitoringService.Host(at)], [], at);

    [Fact]
    public void Starts_in_starting_with_no_data()
    {
        Assert.Equal(MonitoringHealth.Starting, _state.GetStatus().Health);
        Assert.Null(_state.LatestSnapshot);
    }

    [Fact]
    public void A_success_is_healthy()
    {
        _state.RecordSuccess(Snapshot(Start));

        var status = _state.GetStatus();
        Assert.Equal(MonitoringHealth.Healthy, status.Health);
        Assert.Equal(Start, status.LastSuccessAtUtc);
    }

    [Fact]
    public void A_failure_keeps_the_last_snapshot_and_is_degraded_while_recent()
    {
        var snapshot = Snapshot(Start);
        _state.RecordSuccess(snapshot);
        _time.Advance(TimeSpan.FromSeconds(15));

        Assert.Equal(1, _state.RecordFailure("monitoring.unavailable"));

        var status = _state.GetStatus();
        Assert.Equal(MonitoringHealth.Degraded, status.Health);
        Assert.Equal("monitoring.unavailable", status.LastErrorCode);
        Assert.Same(snapshot, _state.LatestSnapshot);
    }

    [Fact]
    public void Becomes_unavailable_once_the_last_success_is_stale()
    {
        _state.RecordSuccess(Snapshot(Start));
        _state.RecordFailure("monitoring.unavailable");

        _time.Advance(TimeSpan.FromSeconds(61));

        Assert.Equal(MonitoringHealth.Unavailable, _state.GetStatus().Health);
    }

    [Fact]
    public void Failing_without_ever_succeeding_is_unavailable()
    {
        _state.RecordFailure("monitoring.unavailable");

        Assert.Equal(MonitoringHealth.Unavailable, _state.GetStatus().Health);
    }

    [Fact]
    public void A_poll_that_never_finishes_does_not_stay_healthy()
    {
        // Regression: found in a live outage test. The poll in flight took ~12s to fail, and
        // readers saw Healthy the whole time while the data aged.
        _state.RecordSuccess(Snapshot(Start));

        _time.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(MonitoringHealth.Healthy, _state.GetStatus().Health);

        _time.Advance(TimeSpan.FromSeconds(31)); // Past StaleAfter with no new result at all.
        Assert.Equal(MonitoringHealth.Unavailable, _state.GetStatus().Health);
    }

    [Fact]
    public void A_success_resets_the_failure_count()
    {
        _state.RecordFailure("x");
        _state.RecordFailure("x");

        _state.RecordSuccess(Snapshot(Start));

        Assert.Equal(0, _state.ConsecutiveFailures);
        Assert.Null(_state.GetStatus().LastErrorCode);
    }

    [Fact]
    public void Persistence_is_due_first_and_then_once_per_interval()
    {
        Assert.True(_state.IsPersistDue());
        _state.RecordPersistResult(succeeded: true);
        Assert.False(_state.IsPersistDue());

        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.True(_state.IsPersistDue());
    }

    [Fact]
    public void A_failed_persist_is_flagged_and_retried_on_the_next_poll()
    {
        _state.RecordPersistResult(succeeded: false);

        Assert.True(_state.GetStatus().PersistenceFailing);
        Assert.True(_state.IsPersistDue());
    }
}
