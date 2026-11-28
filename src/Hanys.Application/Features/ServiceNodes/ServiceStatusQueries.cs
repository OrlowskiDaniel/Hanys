using Hanys.Application.Common;
using Hanys.Application.Interfaces.Persistence;
using Hanys.Contracts.Responses;
using Hanys.Domain.Entities;
using Hanys.Domain.ValueObjects;
using Status = Hanys.Domain.Enums.ServiceStatus;

namespace Hanys.Application.Features.ServiceNodes;

internal sealed class ServiceStatusQueries(IServiceNodeRepository nodes) : IServiceStatusQueries
{
    public async Task<ServiceStatusOverviewResponse> GetOverviewAsync(CancellationToken cancellationToken = default)
    {
        var all = await nodes.ListAsync(cancellationToken);
        var slugsById = all.ToDictionary(node => node.Id, node => node.Slug.Value);

        var services = all
            .Select(node => ToResponse(node, node.ParentId is { } parentId ? slugsById.GetValueOrDefault(parentId) : null))
            .ToList();

        var counts = new ServiceStatusCounts(
            Total: all.Count,
            Healthy: all.Count(node => node.Status == Status.Healthy),
            Degraded: all.Count(node => node.Status == Status.Degraded),
            Unavailable: all.Count(node => node.Status == Status.Unavailable),
            Unknown: all.Count(node => node.Status == Status.Unknown));

        return new ServiceStatusOverviewResponse(Rollup(counts).ToString(), counts, services);
    }

    public async Task<Result<ServiceNodeResponse>> GetBySlugAsync(string slug, CancellationToken cancellationToken = default) =>
        Slug.TryCreate(slug, out var parsed) && await nodes.GetBySlugAsync(parsed, cancellationToken) is { } node
            ? ToResponse(node, node.Parent?.Slug.Value)
            : ServiceNodeErrors.NotFound(slug);

    /// <summary>Combines node statuses into one headline status for the dashboard.</summary>
    internal static Status Rollup(ServiceStatusCounts counts)
    {
        if (counts.Unknown == counts.Total)
        {
            return Status.Unknown; // Also covers "no nodes yet".
        }

        if (counts.Healthy == counts.Total)
        {
            return Status.Healthy;
        }

        return counts.Unavailable == counts.Total ? Status.Unavailable : Status.Degraded;
    }

    private static ServiceNodeResponse ToResponse(ServiceNode node, string? parentSlug) => new(
        node.Name,
        node.Slug.Value,
        node.Description,
        node.Status.ToString(),
        parentSlug);
}

internal static class ServiceNodeErrors
{
    public static Error NotFound(string slug) =>
        Error.NotFound("service_node.not_found", $"Service '{slug}' was not found.");
}
