using Hanys.Application.Interfaces.Persistence;
using Hanys.Domain.Entities;
using Hanys.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;

namespace Hanys.Infrastructure.Persistence.Repositories;

internal sealed class ProjectRepository(ApplicationDbContext dbContext) : IProjectRepository
{
    public Task<Project?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        dbContext.Projects.SingleOrDefaultAsync(project => project.Id == id, cancellationToken);

    public Task<Project?> GetBySlugAsync(Slug slug, CancellationToken cancellationToken = default) =>
        dbContext.Projects.SingleOrDefaultAsync(project => project.Slug == slug, cancellationToken);

    public async Task<IReadOnlyList<Project>> ListAsync(CancellationToken cancellationToken = default) =>
        await dbContext.Projects
            .AsNoTracking()
            .OrderBy(project => project.DisplayOrder)
            .ThenBy(project => project.Name)
            .ToListAsync(cancellationToken);

    public Task<bool> SlugExistsAsync(Slug slug, CancellationToken cancellationToken = default) =>
        dbContext.Projects.AnyAsync(project => project.Slug == slug, cancellationToken);

    public void Add(Project project) => dbContext.Projects.Add(project);

    public void Remove(Project project) => dbContext.Projects.Remove(project);
}
