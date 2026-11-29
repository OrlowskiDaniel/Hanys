using Hanys.Application.Common;
using Hanys.Application.Interfaces.Monitoring;
using Microsoft.Extensions.Options;

namespace Hanys.Application.Features.Monitoring;

/// <summary>Current metrics for dashboards, with how fresh they are.</summary>
/// <param name="Health">The poller's state when this was read.</param>
/// <param name="IsStale">True when this is fallback data: the latest poll failed, so these are
/// the last values that were read successfully.</param>
/// <param name="DataAsOfUtc">When these values were read from Prometheus.</param>
/// <param name="DataAge">How old they are. Show it when <see cref="IsStale"/> is true.</param>
public sealed record LiveMonitoringView(
    MonitoringHealth Health,
    bool IsStale,
    DateTimeOffset DataAsOfUtc,
    TimeSpan DataAge,
    IReadOnlyList<HostMetrics> Hosts,
    IReadOnlyList<ContainerMetrics> Containers);

/// <summary>
/// The read side of monitoring, for the dashboard, SignalR and the public API. It answers from
/// the poller's cached snapshot, so it's instant and never calls Prometheus. When Prometheus is
/// down, that cache is the fallback.
/// </summary>
public interface ILiveMonitoringQueries
{
    /// <returns>
    /// Fresh data; or, while Prometheus is down, the last good data flagged
    /// <see cref="LiveMonitoringView.IsStale"/>; or an <see cref="ErrorType.Unavailable"/> error
    /// when there's no data yet or it's older than <c>MaxFallbackAge</c>.
    /// </returns>
    Result<LiveMonitoringView> GetCurrent();
}

internal sealed class LiveMonitoringQueries(
    MonitoringState state,
    IOptions<MonitoringPollingOptions> options,
    TimeProvider timeProvider) : ILiveMonitoringQueries
{
    public Result<LiveMonitoringView> GetCurrent()
    {
        var status = state.GetStatus();
        if (state.LatestSnapshot is not { } snapshot)
        {
            return status.Health == MonitoringHealth.Starting
                ? Error.Unavailable("monitoring.starting", "Metrics are not available yet.")
                : Error.Unavailable("monitoring.unavailable", "Infrastructure metrics are temporarily unavailable.");
        }

        var age = timeProvider.GetUtcNow() - snapshot.PolledAtUtc;
        if (age > options.Value.MaxFallbackAge)
        {
            return Error.Unavailable("monitoring.unavailable", "Infrastructure metrics are temporarily unavailable.");
        }

        return new LiveMonitoringView(
            status.Health,
            IsStale: status.Health != MonitoringHealth.Healthy,
            snapshot.PolledAtUtc,
            age < TimeSpan.Zero ? TimeSpan.Zero : age,
            snapshot.Hosts,
            snapshot.Containers);
    }
}
