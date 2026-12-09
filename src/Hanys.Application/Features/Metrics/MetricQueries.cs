using Hanys.Application.Common;
using Hanys.Application.Features.ServiceNodes;
using Hanys.Application.Interfaces.Persistence;
using Hanys.Contracts.Requests;
using Hanys.Contracts.Responses;
using Hanys.Domain.Entities;
using Hanys.Domain.ValueObjects;

namespace Hanys.Application.Features.Metrics;

internal sealed class MetricQueries(
    IServiceNodeRepository nodes,
    IServerMetricRepository metrics,
    TimeProvider timeProvider) : IMetricQueries
{
    public static readonly TimeSpan DefaultHistoryWindow = TimeSpan.FromHours(1);

    /// <summary>Caps the response size: 24 hours of 15-second samples is about 5,800 points.</summary>
    public static readonly TimeSpan MaxHistoryWindow = TimeSpan.FromHours(24);

    public async Task<Result<MetricSnapshotResponse>> GetLatestAsync(
        string nodeSlug,
        CancellationToken cancellationToken = default)
    {
        var nodeId = await FindNodeIdAsync(nodeSlug, cancellationToken);
        if (nodeId is null)
        {
            return ServiceNodeErrors.NotFound(nodeSlug);
        }

        return await metrics.GetLatestAsync(nodeId.Value, cancellationToken) is { } latest
            ? ToResponse(latest)
            : Error.NotFound("metrics.not_found", $"No metrics have been recorded for '{nodeSlug}' yet.");
    }

    public async Task<Result<MetricHistoryResponse>> GetHistoryAsync(
        string nodeSlug,
        MetricHistoryRequest request,
        CancellationToken cancellationToken = default)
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
            errors.Add("to", $"The time window cannot exceed {MaxHistoryWindow.TotalHours:0} hours.");
        }

        if (errors.HasErrors)
        {
            return errors.ToError();
        }

        var nodeId = await FindNodeIdAsync(nodeSlug, cancellationToken);
        if (nodeId is null)
        {
            return ServiceNodeErrors.NotFound(nodeSlug);
        }

        var points = await metrics.GetRangeAsync(nodeId.Value, from, to, cancellationToken);
        return new MetricHistoryResponse(Slug.Create(nodeSlug).Value, from, to, points.Select(ToResponse).ToList());
    }

    private async Task<Guid?> FindNodeIdAsync(string nodeSlug, CancellationToken cancellationToken) =>
        Slug.TryCreate(nodeSlug, out var slug) ? await nodes.FindIdBySlugAsync(slug, cancellationToken) : null;

    private static MetricSnapshotResponse ToResponse(ServerMetric metric) => new(
        metric.RecordedAtUtc,
        metric.CpuUsage.Value,
        ToResponse(metric.Memory),
        ToResponse(metric.Disk),
        (long)metric.Uptime.TotalSeconds);

    private static ResourceUsageResponse ToResponse(ResourceUsage usage) =>
        new(usage.UsedBytes, usage.TotalBytes, usage.UsedPercentage.Value);
}
