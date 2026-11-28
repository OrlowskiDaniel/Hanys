using Hanys.Application.Interfaces.Persistence;
using Hanys.Domain.Entities;
using Hanys.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;

namespace Hanys.Infrastructure.Persistence.Repositories;

internal sealed class ServiceNodeRepository(ApplicationDbContext dbContext) : IServiceNodeRepository
{
    public Task<ServiceNode?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        WithRelatives().SingleOrDefaultAsync(node => node.Id == id, cancellationToken);

    public Task<ServiceNode?> GetBySlugAsync(Slug slug, CancellationToken cancellationToken = default) =>
        WithRelatives().SingleOrDefaultAsync(node => node.Slug == slug, cancellationToken);

    public async Task<IReadOnlyList<ServiceNode>> ListAsync(CancellationToken cancellationToken = default) =>
        await dbContext.ServiceNodes
            .AsNoTracking()
            .OrderBy(node => node.Name)
            .ToListAsync(cancellationToken);

    public Task<bool> SlugExistsAsync(Slug slug, CancellationToken cancellationToken = default) =>
        dbContext.ServiceNodes.AnyAsync(node => node.Slug == slug, cancellationToken);

    public void Add(ServiceNode node) => dbContext.ServiceNodes.Add(node);

    public void Remove(ServiceNode node) => dbContext.ServiceNodes.Remove(node);

    private IQueryable<ServiceNode> WithRelatives() =>
        dbContext.ServiceNodes
            .Include(node => node.Parent)
            .Include(node => node.Children)
            .AsSplitQuery();
}
