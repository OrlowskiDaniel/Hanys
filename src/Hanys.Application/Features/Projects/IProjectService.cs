using Hanys.Application.Common;
using Hanys.Contracts.Requests;
using Hanys.Contracts.Responses;

namespace Hanys.Application.Features.Projects;

/// <summary>Portfolio project management. Reads are public; writes are for the admin area.</summary>
public interface IProjectService
{
    /// <summary>All projects, ordered for display.</summary>
    Task<IReadOnlyList<ProjectResponse>> ListAsync(CancellationToken cancellationToken = default);

    Task<Result<ProjectResponse>> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>A malformed slug is reported as not found.</summary>
    Task<Result<ProjectResponse>> GetBySlugAsync(string slug, CancellationToken cancellationToken = default);

    /// <returns>The created project, a validation error, or a conflict if the slug is taken.</returns>
    Task<Result<ProjectResponse>> CreateAsync(CreateProjectRequest request, CancellationToken cancellationToken = default);

    /// <returns>The updated project, not found, a validation error, or a conflict if the new slug is taken.</returns>
    Task<Result<ProjectResponse>> UpdateAsync(Guid id, UpdateProjectRequest request, CancellationToken cancellationToken = default);

    Task<Result> DeleteAsync(Guid id, CancellationToken cancellationToken = default);
}
