using Hanys.Domain.Enums;

namespace Hanys.Domain.Entities;

/// <summary>
/// A node in the homelab topology: a host, a container or a service.
/// Nodes form a tree, for example a host that runs several containers.
/// </summary>
public sealed class ServiceNode
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required string Name { get; set; }

    /// <summary>URL-friendly unique identifier.</summary>
    public required string Slug { get; set; }

    public string? Description { get; set; }

    public ServiceStatus Status { get; set; } = ServiceStatus.Unknown;

    public Guid? ParentId { get; set; }

    public ServiceNode? Parent { get; set; }

    public ICollection<ServiceNode> Children { get; } = [];

    public ICollection<ServerMetric> Metrics { get; } = [];

    public DateTimeOffset CreatedAtUtc { get; init; }
}
