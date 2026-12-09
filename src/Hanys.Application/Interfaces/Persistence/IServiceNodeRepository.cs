using Hanys.Domain.Entities;
using Hanys.Domain.ValueObjects;

namespace Hanys.Application.Interfaces.Persistence;

public interface IServiceNodeRepository
{
    /// <summary>
    /// Returns a tracked node with its children and its full ancestor chain loaded, so
    /// <see cref="ServiceNode.AttachTo"/> can rule out cycles. Returns <see langword="null"/> if not found.
    /// </summary>
    Task<ServiceNode?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    /// <inheritdoc cref="GetByIdAsync"/>
    Task<ServiceNode?> GetBySlugAsync(Slug slug, CancellationToken cancellationToken = default);

    /// <summary>Cheap lookup of a node's id, without loading or tracking the node.</summary>
    Task<Guid?> FindIdBySlugAsync(Slug slug, CancellationToken cancellationToken = default);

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
