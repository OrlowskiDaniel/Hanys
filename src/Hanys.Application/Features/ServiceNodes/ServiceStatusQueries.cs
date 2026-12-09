using Hanys.Application.Common;
using Hanys.Application.Interfaces.Persistence;
using Hanys.Contracts.Requests;
using Hanys.Contracts.Responses;
using Hanys.Domain.Entities;
using Hanys.Domain.Services;
using Hanys.Domain.ValueObjects;
using Status = Hanys.Domain.Enums.ServiceStatus;

namespace Hanys.Application.Features.ServiceNodes;

internal sealed class ServiceStatusQueries(
    IServiceNodeRepository nodes,
    IServiceStatusChangeRepository history,
    TimeProvider timeProvider) : IServiceStatusQueries
{
    public static readonly TimeSpan DefaultHistoryWindow = TimeSpan.FromHours(24);
    public static readonly TimeSpan MaxHistoryWindow = TimeSpan.FromDays(30);

    public async Task<ServiceStatusOverviewResponse> GetOverviewAsync(CancellationToken cancellationToken = default)
    {
        // Private nodes are dropped before anything else, so they can't leak through a parent slug either.
        var all = (await nodes.ListAsync(cancellationToken)).Where(node => node.IsPublic).ToList();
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
        await FindPublicAsync(slug, cancellationToken) is { } node
            ? ToResponse(node, node.Parent is { IsPublic: true } parent ? parent.Slug.Value : null)
            : ServiceNodeErrors.NotFound(slug);

    public async Task<Result<ServiceStatusHistoryResponse>> GetHistoryAsync(
        string slug, ServiceHistoryRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var to = (request.To ?? timeProvider.GetUtcNow()).ToUniversalTime();
        var from = (request.From ?? to - DefaultHistoryWindow).ToUniversalTime();
        var errors = new ValidationErrors();
        if (from >= to)
        {
            errors.Add("from", "From must be earlier than To.");
        }
        else if (to - from > MaxHistoryWindow)
        {
            errors.Add("to", $"The time window cannot exceed {MaxHistoryWindow.TotalDays:0} days.");
        }

        if (errors.HasErrors)
        {
            return errors.ToError();
        }

        if (await FindPublicAsync(slug, cancellationToken) is not { } node)
        {
            return ServiceNodeErrors.NotFound(slug);
        }

        var (atStart, changes) = await history.GetHistoryAsync(node.Id, from, to, cancellationToken);
        var availability = Availability.Calculate(atStart, changes, from, to);

        return new ServiceStatusHistoryResponse(
            node.Slug.Value,
            from,
            to,
            atStart.ToString(),
            availability.Ratio is { } ratio ? Math.Round(ratio * 100, 3) : null,
            (long)availability.Up.TotalSeconds,
            (long)availability.Down.TotalSeconds,
            (long)availability.Unknown.TotalSeconds,
            changes.Select(change => new ServiceStatusChangeResponse(
                change.FromStatus.ToString(), change.ToStatus.ToString(), change.ChangedAtUtc, change.Reason)).ToList());
    }

    private async Task<ServiceNode?> FindPublicAsync(string slug, CancellationToken cancellationToken) =>
        Slug.TryCreate(slug, out var parsed) && await nodes.GetBySlugAsync(parsed, cancellationToken) is { IsPublic: true } node
            ? node
            : null;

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
        parentSlug,
        node.Kind.ToString());
}

internal static class ServiceNodeErrors
{
    public static Error NotFound(string slug) =>
        Error.NotFound("service_node.not_found", $"Service '{slug}' was not found.");
}
