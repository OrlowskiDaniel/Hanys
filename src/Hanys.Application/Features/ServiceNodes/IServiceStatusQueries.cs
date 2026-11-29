using Hanys.Application.Common;
using Hanys.Contracts.Requests;
using Hanys.Contracts.Responses;

namespace Hanys.Application.Features.ServiceNodes;

/// <summary>
/// Read-only status of the homelab nodes, safe to expose publicly: only nodes marked public are
/// ever returned, and a private node is indistinguishable from one that doesn't exist.
/// </summary>
public interface IServiceStatusQueries
{
    Task<ServiceStatusOverviewResponse> GetOverviewAsync(CancellationToken cancellationToken = default);

    /// <summary>A malformed slug, or a private node, is reported as not found.</summary>
    Task<Result<ServiceNodeResponse>> GetBySlugAsync(string slug, CancellationToken cancellationToken = default);

    /// <summary>Status transitions and availability over a window (default 24 h, at most 30 days).</summary>
    Task<Result<ServiceStatusHistoryResponse>> GetHistoryAsync(
        string slug, ServiceHistoryRequest request, CancellationToken cancellationToken = default);
}
