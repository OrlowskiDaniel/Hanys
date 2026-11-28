using Hanys.Domain.Entities;
using Hanys.Domain.ValueObjects;

namespace Hanys.Application.Interfaces.Persistence;

public interface IProjectRepository
{
    /// <summary>Returns a tracked project for updates, or <see langword="null"/>.</summary>
    Task<Project?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    Task<Project?> GetBySlugAsync(Slug slug, CancellationToken cancellationToken = default);

    /// <summary>Read-only list ordered by display order, then name.</summary>
    Task<IReadOnlyList<Project>> ListAsync(CancellationToken cancellationToken = default);

    Task<bool> SlugExistsAsync(Slug slug, CancellationToken cancellationToken = default);

    void Add(Project project);

    void Remove(Project project);
}
