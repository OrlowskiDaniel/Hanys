using Hanys.Application.Common;
using Hanys.Contracts.Requests;
using Hanys.Contracts.Responses;

namespace Hanys.Application.Features.Metrics;

/// <summary>Read-only access to recorded resource metrics, by node slug.</summary>
public interface IMetricQueries
{
    /// <returns>The newest snapshot, or not found if the node is unknown or has no metrics yet.</returns>
    Task<Result<MetricSnapshotResponse>> GetLatestAsync(string nodeSlug, CancellationToken cancellationToken = default);

    /// <returns>
    /// Snapshots in the requested window (at most <see cref="MetricQueries.MaxHistoryWindow"/>),
    /// a validation error for a bad window, or not found for an unknown node.
    /// </returns>
    Task<Result<MetricHistoryResponse>> GetHistoryAsync(
        string nodeSlug,
        MetricHistoryRequest request,
        CancellationToken cancellationToken = default);
}
