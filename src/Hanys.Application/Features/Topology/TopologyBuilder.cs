using Hanys.Application.Features.Monitoring;
using Hanys.Application.Features.ServiceHealth;
using Hanys.Application.Features.ServiceNodes;
using Hanys.Contracts.Responses;
using Hanys.Domain.Entities;
using Hanys.Domain.Enums;
using Hanys.Domain.ValueObjects;

namespace Hanys.Application.Features.Topology;

/// <summary>
/// Builds the public topology from its sources. Pure: same inputs, same output, so the rules
/// below are unit-tested directly.
/// <list type="bullet">
/// <item><b>Visibility:</b> only public nodes. A private parent is never named, and a dependency
/// is only shown when both ends are public.</item>
/// <item><b>Services:</b> status and details come from the live health checks; until a service
/// has been checked, its last stored status.</item>
/// <item><b>Hosts:</b> no health check of their own; their status follows their metrics. Healthy
/// while fresh metrics arrive, Degraded when they're stale, Unavailable when they've stopped.</item>
/// </list>
/// </summary>
public static class TopologyBuilder
{
    public static TopologyResponse Build(
        IReadOnlyList<ServiceNode>? nodes,
        IReadOnlyList<ServiceHealthSnapshot> checks,
        MonitoringSnapshot? metrics,
        MonitoringHealth metricsHealth,
        IReadOnlyList<MonitoredServiceDefinition> definitions,
        DateTimeOffset nowUtc)
    {
        if (nodes is null)
        {
            return new TopologyResponse(ServiceStatus.Unknown.ToString(), [], [], nowUtc, IsLoaded: false);
        }

        var visible = nodes.Where(node => node.IsPublic).ToList();
        var slugsById = visible.ToDictionary(node => node.Id, node => node.Slug.Value);
        var checksBySlug = checks.ToDictionary(check => check.Slug, StringComparer.Ordinal);

        var result = visible
            .OrderBy(node => node.Kind).ThenBy(node => node.Name, StringComparer.OrdinalIgnoreCase)
            .Select(node => node.Kind == ServiceNodeKind.Host
                ? HostNode(node, metrics, metricsHealth)
                : ServiceNodeResponse(node, checksBySlug.GetValueOrDefault(node.Slug.Value)))
            .Select(response => response with
            {
                ParentSlug = nodes.FirstOrDefault(node => node.Slug.Value == response.Slug)?.ParentId is { } parentId
                    ? slugsById.GetValueOrDefault(parentId)
                    : null
            })
            .ToList();

        var publicSlugs = result.Select(node => node.Slug).ToHashSet(StringComparer.Ordinal);
        var dependencies = definitions
            .Where(definition => publicSlugs.Contains(definition.Slug))
            .SelectMany(definition => definition.DependsOn
                .Where(publicSlugs.Contains)
                .Select(target => new TopologyDependencyResponse(definition.Slug, target)))
            .Distinct()
            .ToList();

        var statuses = result.Select(node => Enum.Parse<ServiceStatus>(node.Status)).ToList();
        var overall = ServiceStatusQueries.Rollup(new ServiceStatusCounts(
            statuses.Count,
            statuses.Count(s => s == ServiceStatus.Healthy),
            statuses.Count(s => s == ServiceStatus.Degraded),
            statuses.Count(s => s == ServiceStatus.Unavailable),
            statuses.Count(s => s == ServiceStatus.Unknown)));

        return new TopologyResponse(overall.ToString(), result, dependencies, nowUtc, IsLoaded: true);
    }

    private static TopologyNodeResponse ServiceNodeResponse(ServiceNode node, ServiceHealthSnapshot? check) => new(
        node.Slug.Value,
        node.Name,
        node.Kind.ToString(),
        (check?.Status ?? node.Status).ToString(),
        null,
        node.Description,
        new TopologyNodeLive(check?.LastCheckedAtUtc, check?.LastResponseMs, check?.LastCode, null, null, null, null));

    private static TopologyNodeResponse HostNode(ServiceNode node, MonitoringSnapshot? metrics, MonitoringHealth health)
    {
        // Hosts are matched to their metrics by name, the same way the poller registered them.
        var host = metrics?.Hosts.FirstOrDefault(h => Slug.TryCreateFromName(h.Host, out var slug) && slug == node.Slug);
        var status = host is null
            ? node.Status
            : health switch
            {
                MonitoringHealth.Healthy => ServiceStatus.Healthy,
                MonitoringHealth.Degraded => ServiceStatus.Degraded,
                MonitoringHealth.Unavailable => ServiceStatus.Unavailable,
                _ => ServiceStatus.Unknown
            };

        return new TopologyNodeResponse(
            node.Slug.Value,
            node.Name,
            node.Kind.ToString(),
            status.ToString(),
            null,
            node.Description,
            new TopologyNodeLive(
                host?.CollectedAtUtc,
                null,
                null,
                host?.CpuUsage is { } cpu ? Math.Round(cpu.Value, 1) : null,
                host?.Memory is { } memory ? Math.Round(memory.UsedPercentage.Value, 1) : null,
                host?.Disk is { } disk ? Math.Round(disk.UsedPercentage.Value, 1) : null,
                host?.Uptime is { } uptime ? (long)uptime.TotalSeconds : null));
    }
}
