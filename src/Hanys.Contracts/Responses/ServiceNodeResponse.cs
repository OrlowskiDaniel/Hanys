namespace Hanys.Contracts.Responses;

/// <summary>
/// Public view of a homelab node. Nodes are identified by slug; internal ids are not exposed.
/// </summary>
/// <param name="Status"><c>Unknown</c>, <c>Healthy</c>, <c>Degraded</c> or <c>Unavailable</c>.</param>
/// <param name="ParentSlug">The node this one runs on, or <see langword="null"/> for a root (or a
/// parent that isn't public).</param>
/// <param name="Kind"><c>Host</c>, <c>Container</c> or <c>Service</c>.</param>
public sealed record ServiceNodeResponse(
    string Name,
    string Slug,
    string? Description,
    string Status,
    string? ParentSlug,
    string Kind);
