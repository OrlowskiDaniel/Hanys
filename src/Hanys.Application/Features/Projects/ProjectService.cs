using Hanys.Application.Common;
using Hanys.Application.Features.Audit;
using Hanys.Application.Interfaces.Persistence;
using Hanys.Contracts.Requests;
using Hanys.Contracts.Responses;
using Hanys.Domain.Entities;
using Hanys.Domain.ValueObjects;

namespace Hanys.Application.Features.Projects;

internal sealed class ProjectService(
    IProjectRepository projects,
    IUnitOfWork unitOfWork,
    AuditTrail audit,
    TimeProvider timeProvider) : IProjectService
{
    public async Task<IReadOnlyList<ProjectResponse>> ListAsync(CancellationToken cancellationToken = default) =>
        (await projects.ListAsync(cancellationToken)).Select(ToResponse).ToList();

    public async Task<Result<ProjectResponse>> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        await projects.GetByIdAsync(id, cancellationToken) is { } project
            ? ToResponse(project)
            : ProjectErrors.NotFound(id.ToString());

    public async Task<Result<ProjectResponse>> GetBySlugAsync(string slug, CancellationToken cancellationToken = default) =>
        Slug.TryCreate(slug, out var parsed) && await projects.GetBySlugAsync(parsed, cancellationToken) is { } project
            ? ToResponse(project)
            : ProjectErrors.NotFound(slug);

    public async Task<Result<ProjectResponse>> CreateAsync(
        CreateProjectRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var input = ProjectInput.Validate(
            request.Name, request.Slug, request.Summary, request.RepositoryUrl, request.DisplayOrder);
        if (!input.IsSuccess)
        {
            return input.Error;
        }

        var valid = input.Value;
        if (await projects.SlugExistsAsync(valid.Slug, cancellationToken))
        {
            return ProjectErrors.SlugTaken(valid.Slug);
        }

        var project = Project.Create(
            valid.Name, valid.Slug, valid.Summary, valid.RepositoryUrl, valid.DisplayOrder, timeProvider.GetUtcNow());
        projects.Add(project);
        await audit.RecordAsync(AuditActions.ProjectCreated, valid.Slug.Value, valid.Name, cancellationToken);

        return await SaveAsync(project, valid.Slug, cancellationToken);
    }

    public async Task<Result<ProjectResponse>> UpdateAsync(
        Guid id,
        UpdateProjectRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var project = await projects.GetByIdAsync(id, cancellationToken);
        if (project is null)
        {
            return ProjectErrors.NotFound(id.ToString());
        }

        var input = ProjectInput.Validate(
            request.Name, request.Slug, request.Summary, request.RepositoryUrl, request.DisplayOrder);
        if (!input.IsSuccess)
        {
            return input.Error;
        }

        var valid = input.Value;
        if (valid.Slug != project.Slug && await projects.SlugExistsAsync(valid.Slug, cancellationToken))
        {
            return ProjectErrors.SlugTaken(valid.Slug);
        }

        var previousSlug = project.Slug;
        project.UpdateDetails(
            valid.Name, valid.Slug, valid.Summary, valid.RepositoryUrl, valid.DisplayOrder, timeProvider.GetUtcNow());
        await audit.RecordAsync(AuditActions.ProjectUpdated, valid.Slug.Value,
            previousSlug == valid.Slug ? valid.Name : $"{valid.Name} (renamed from {previousSlug.Value})", cancellationToken);

        return await SaveAsync(project, valid.Slug, cancellationToken);
    }

    public async Task<Result> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var project = await projects.GetByIdAsync(id, cancellationToken);
        if (project is null)
        {
            return ProjectErrors.NotFound(id.ToString());
        }

        projects.Remove(project);
        await audit.RecordAsync(AuditActions.ProjectDeleted, project.Slug.Value, project.Name, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    private async Task<Result<ProjectResponse>> SaveAsync(Project project, Slug slug, CancellationToken cancellationToken)
    {
        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (UniqueConstraintViolationException)
        {
            // Another request claimed the slug between our check and this save.
            return ProjectErrors.SlugTaken(slug);
        }

        return ToResponse(project);
    }

    private static ProjectResponse ToResponse(Project project) => new(
        project.Id,
        project.Name,
        project.Slug.Value,
        project.Summary,
        project.RepositoryUrl?.AbsoluteUri,
        project.DisplayOrder,
        project.CreatedAtUtc,
        project.UpdatedAtUtc);
}

internal static class ProjectErrors
{
    public static Error NotFound(string idOrSlug) =>
        Error.NotFound("project.not_found", $"Project '{idOrSlug}' was not found.");

    public static Error SlugTaken(Slug slug) =>
        Error.Conflict("project.slug_taken", $"A project with slug '{slug}' already exists.");
}
