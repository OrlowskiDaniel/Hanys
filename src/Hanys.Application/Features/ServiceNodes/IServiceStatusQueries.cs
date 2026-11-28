using Hanys.Application.Common;
using Hanys.Contracts.Responses;

namespace Hanys.Application.Features.ServiceNodes;

/// <summary>Read-only status of the homelab nodes, safe to expose publicly.</summary>
public interface IServiceStatusQueries
{
    Task<ServiceStatusOverviewResponse> GetOverviewAsync(CancellationToken cancellationToken = default);

    /// <summary>A malformed slug is reported as not found.</summary>
    Task<Result<ServiceNodeResponse>> GetBySlugAsync(string slug, CancellationToken cancellationToken = default);
}
