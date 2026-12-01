using Hanys.Application.Features.GitHubSync;
using Hanys.Application.Features.Monitoring;
using Hanys.Application.Features.Topology;
using Hanys.Application.Interfaces.GitHub;
using Hanys.Contracts.Responses;
using Hanys.Domain.Enums;
using Microsoft.Extensions.Options;

namespace Hanys.Application.Features.SiteStatus;

/// <summary>The public status summary. Safe to call often: every part is read from memory.</summary>
public interface IPublicStatusQueries
{
    ApiStatusResponse GetCurrent();
}

internal sealed class PublicStatusQueries(
    IPublicMonitoringFeed monitoring,
    TopologyState topology,
    GitHubSyncState sync,
    IGitHubService github,
    IOptions<GitHubSyncOptions> syncOptions) : IPublicStatusQueries
{
    public ApiStatusResponse GetCurrent()
    {
        var metrics = monitoring.GetCurrent();
        var monitoringSummary = new MonitoringStatusSummary(metrics.Status, metrics.IsStale, metrics.DataAsOfUtc);

        // Live status of the public nodes (the topology is the in-memory, sanitized view).
        var current = topology.GetCurrent();
        var statuses = current.Nodes.Select(node => node.Status).ToList();
        var counts = new ServiceStatusCounts(
            statuses.Count,
            statuses.Count(status => status == nameof(ServiceStatus.Healthy)),
            statuses.Count(status => status == nameof(ServiceStatus.Degraded)),
            statuses.Count(status => status == nameof(ServiceStatus.Unavailable)),
            statuses.Count(status => status == nameof(ServiceStatus.Unknown)));
        var servicesSummary = new ServicesStatusSummary(current.OverallStatus, counts);

        var snapshot = sync.Snapshot();
        var syncStatus = !syncOptions.Value.Enabled || !github.IsConfigured ? "Disabled"
            : snapshot.IsRunning ? "Running"
            : "Idle";
        var repositories = new RepositorySyncSummary(syncStatus, snapshot.LastSucceededAtUtc);

        return new ApiStatusResponse(
            Rollup(monitoringSummary.Status, servicesSummary.Status, current.IsLoaded),
            monitoringSummary,
            servicesSummary,
            repositories);
    }

    /// <summary>
    /// GitHub isn't part of the rollup: a sync failure leaves the last good data in place, so
    /// nothing a visitor sees is affected.
    /// </summary>
    internal static string Rollup(string monitoringStatus, string servicesStatus, bool topologyLoaded)
    {
        if (monitoringStatus == nameof(MonitoringHealth.Starting) || !topologyLoaded)
        {
            return "Starting";
        }

        return monitoringStatus == nameof(MonitoringHealth.Healthy) && servicesStatus == nameof(ServiceStatus.Healthy)
            ? "Healthy"
            : "Degraded";
    }
}
