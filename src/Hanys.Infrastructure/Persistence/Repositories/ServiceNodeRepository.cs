using Hanys.Application.Interfaces.Persistence;
using Hanys.Domain.Entities;
using Hanys.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;

namespace Hanys.Infrastructure.Persistence.Repositories;

internal sealed class ServiceNodeRepository(ApplicationDbContext dbContext) : IServiceNodeRepository
{
    public async Task<ServiceNode?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        await LoadAncestorsAsync(
            await WithChildren().SingleOrDefaultAsync(node => node.Id == id, cancellationToken),
            cancellationToken);

    public async Task<ServiceNode?> GetBySlugAsync(Slug slug, CancellationToken cancellationToken = default) =>
        await LoadAncestorsAsync(
            await WithChildren().SingleOrDefaultAsync(node => node.Slug == slug, cancellationToken),
            cancellationToken);

    public async Task<Guid?> FindIdBySlugAsync(Slug slug, CancellationToken cancellationToken = default) =>
        await dbContext.ServiceNodes
            .Where(node => node.Slug == slug)
            .Select(node => (Guid?)node.Id)
            .SingleOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<ServiceNode>> ListAsync(CancellationToken cancellationToken = default) =>
        await dbContext.ServiceNodes
            .AsNoTracking()
            .OrderBy(node => node.Name)
            .ToListAsync(cancellationToken);

    public Task<bool> SlugExistsAsync(Slug slug, CancellationToken cancellationToken = default) =>
        dbContext.ServiceNodes.AnyAsync(node => node.Slug == slug, cancellationToken);

    public void Add(ServiceNode node) => dbContext.ServiceNodes.Add(node);

    public void Remove(ServiceNode node) => dbContext.ServiceNodes.Remove(node);

    private IQueryable<ServiceNode> WithChildren() =>
        dbContext.ServiceNodes.Include(node => node.Children);

    /// <summary>
    /// Loads every ancestor of <paramref name="node"/> into the context in one query, so EF Core
    /// links the full <see cref="ServiceNode.Parent"/> chain that cycle checks rely on.
    /// </summary>
    private async Task<ServiceNode?> LoadAncestorsAsync(ServiceNode? node, CancellationToken cancellationToken)
    {
        if (node?.ParentId is not { } parentId)
        {
            return node;
        }

        // CYCLE stops the recursion even if bad data ever forms a loop.
        var ancestorIds = await dbContext.Database.SqlQuery<Guid>($"""
            WITH RECURSIVE ancestors AS (
                SELECT id, parent_id FROM service_nodes WHERE id = {parentId}
                UNION ALL
                SELECT parent.id, parent.parent_id
                FROM service_nodes parent
                JOIN ancestors child ON parent.id = child.parent_id
            ) CYCLE id SET is_cycle USING path
            SELECT id AS "Value" FROM ancestors WHERE NOT is_cycle
            """).ToListAsync(cancellationToken);

        await dbContext.ServiceNodes
            .Where(ancestor => ancestorIds.Contains(ancestor.Id))
            .LoadAsync(cancellationToken);

        return node;
    }
}
