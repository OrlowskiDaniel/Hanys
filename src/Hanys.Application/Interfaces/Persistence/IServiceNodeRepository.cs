using Hanys.Domain.Entities;
using Hanys.Domain.ValueObjects;

namespace Hanys.Application.Interfaces.Persistence;

public interface IServiceNodeRepository
{
    /// <summary>Returns a tracked node with its parent and children loaded, or <see langword="null"/>.</summary>
    Task<ServiceNode?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    Task<ServiceNode?> GetBySlugAsync(Slug slug, CancellationToken cancellationToken = default);

    /// <summary>
    /// Read-only, flat list of every node ordered by name. Build the tree from
    /// <see cref="ServiceNode.ParentId"/>.
    /// </summary>
    Task<IReadOnlyList<ServiceNode>> ListAsync(CancellationToken cancellationToken = default);

    Task<bool> SlugExistsAsync(Slug slug, CancellationToken cancellationToken = default);

    void Add(ServiceNode node);

    /// <summary>Removing a node also removes its metrics. A node that still has children cannot be removed.</summary>
    void Remove(ServiceNode node);
}
