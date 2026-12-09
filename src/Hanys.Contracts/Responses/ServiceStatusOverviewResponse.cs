namespace Hanys.Contracts.Responses;

/// <param name="OverallStatus">
/// <c>Healthy</c> when every node is healthy, <c>Unavailable</c> when every node is down,
/// <c>Unknown</c> when nothing is known yet, otherwise <c>Degraded</c>.
/// </param>
/// <param name="Services">Every node, ordered by name.</param>
public sealed record ServiceStatusOverviewResponse(
    string OverallStatus,
    ServiceStatusCounts Counts,
    IReadOnlyList<ServiceNodeResponse> Services);

public sealed record ServiceStatusCounts(
    int Total,
    int Healthy,
    int Degraded,
    int Unavailable,
    int Unknown);
