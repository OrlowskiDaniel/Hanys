namespace Hanys.Contracts.Responses;

/// <summary>
/// The public homelab topology: nodes in a tree (host → services), service dependencies and
/// live status. Only public nodes appear; a dependency is only listed when both ends are public.
/// </summary>
/// <param name="IsLoaded">False until the node structure has been read once (just after start-up).</param>
public sealed record TopologyResponse(
    string OverallStatus,
    IReadOnlyList<TopologyNodeResponse> Nodes,
    IReadOnlyList<TopologyDependencyResponse> Dependencies,
    DateTimeOffset GeneratedAtUtc,
    bool IsLoaded);

/// <param name="Kind"><c>Host</c>, <c>Container</c> or <c>Service</c>.</param>
/// <param name="Status"><c>Unknown</c>, <c>Healthy</c>, <c>Degraded</c> or <c>Unavailable</c>, live.</param>
/// <param name="ParentSlug">The node it runs on; null for roots.</param>
public sealed record TopologyNodeResponse(
    string Slug,
    string Name,
    string Kind,
    string Status,
    string? ParentSlug,
    string? Description,
    TopologyNodeLive Live);

/// <summary>Live details: health-check results for services, metrics for hosts. Null when not applicable.</summary>
/// <param name="LastResult">The latest check's result code, e.g. <c>ok</c>, <c>slow</c> or <c>timeout</c>.</param>
public sealed record TopologyNodeLive(
    DateTimeOffset? LastCheckedAtUtc,
    double? ResponseMs,
    string? LastResult,
    double? CpuPercent,
    double? MemoryPercent,
    double? DiskPercent,
    long? UptimeSeconds);

/// <summary><see cref="From"/> needs <see cref="To"/> to work (e.g. Grafana → Prometheus).</summary>
public sealed record TopologyDependencyResponse(string From, string To);
