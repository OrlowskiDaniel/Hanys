using Hanys.Application.Interfaces.Monitoring;
using Hanys.Contracts.Realtime;
using Hanys.Contracts.Responses;
using Hanys.Domain.ValueObjects;
using Microsoft.Extensions.Options;

namespace Hanys.Application.Features.Monitoring;

/// <summary>
/// Turns the live monitoring view into the public <see cref="MonitoringUpdate"/>. This is the
/// sanitization boundary: everything that reaches a browser passes through here.
/// </summary>
public interface IPublicMonitoringFeed
{
    /// <summary>Always returns an update. When there's no data, it says so in
    /// <see cref="MonitoringUpdate.Status"/> with empty lists rather than failing.</summary>
    MonitoringUpdate GetCurrent();
}

internal sealed class PublicMonitoringFeed(
    ILiveMonitoringQueries live,
    MonitoringState state,
    IOptionsMonitor<PublicMonitoringOptions> options,
    TimeProvider timeProvider) : IPublicMonitoringFeed
{
    public MonitoringUpdate GetCurrent()
    {
        var now = timeProvider.GetUtcNow();
        var result = live.GetCurrent();
        if (!result.IsSuccess)
        {
            // No usable data. Report the poller's state, never the error's details.
            var status = state.GetStatus().Health == MonitoringHealth.Starting
                ? MonitoringHealth.Starting
                : MonitoringHealth.Unavailable;
            return new MonitoringUpdate(status.ToString(), IsStale: false, null, null, [], [], now);
        }

        var view = result.Value;
        var allowed = new HashSet<string>(options.CurrentValue.Containers, StringComparer.OrdinalIgnoreCase);

        return new MonitoringUpdate(
            view.Health.ToString(),
            view.IsStale,
            view.DataAsOfUtc,
            Math.Round(view.DataAge.TotalSeconds, 1),
            view.Hosts.Select(ToPublic).ToList(),
            view.Containers.Where(container => allowed.Contains(container.Name)).Select(ToPublic).ToList(),
            now);
    }

    private static HostMetricsUpdate ToPublic(HostMetrics host) => new(
        host.Host,
        host.CpuUsage is { } cpu ? Math.Round(cpu.Value, 2) : null,
        ToPublic(host.Memory),
        ToPublic(host.Disk),
        host.Uptime is { } uptime ? (long)uptime.TotalSeconds : null);

    // Deliberately leaves out Image (it reveals software versions) and ComposeProject (internal layout).
    private static ContainerMetricsUpdate ToPublic(ContainerMetrics container) => new(
        container.Name,
        container.ComposeService,
        container.IsRunning,
        container.Health.ToString(),
        container.CpuCores is { } cores ? Math.Round(cores, 4) : null,
        container.MemoryWorkingSetBytes,
        container.MemoryLimitBytes,
        container.Uptime is { } uptime ? (long)uptime.TotalSeconds : null);

    private static ResourceUsageResponse? ToPublic(ResourceUsage? usage) =>
        usage is null ? null : new(usage.UsedBytes, usage.TotalBytes, Math.Round(usage.UsedPercentage.Value, 2));
}
