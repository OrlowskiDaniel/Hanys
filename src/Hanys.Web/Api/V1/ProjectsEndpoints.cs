using Hanys.Application.Features.GitHubSync;
using Hanys.Application.Features.Projects;
using Hanys.Contracts.Api;
using Hanys.Contracts.Responses;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Hanys.Web.Api.V1;

internal static class ProjectsEndpoints
{
    public static void MapProjectsEndpoints(this RouteGroupBuilder api)
    {
        var projects = api.MapGroup("/projects").WithTags("Projects");

        projects.MapGet("/", GetProjects)
            .WithName("GetProjects")
            .WithSummary("Featured portfolio projects")
            .WithDescription("Curated projects, in display order.");

        projects.MapGet("/{slug}", GetProject)
            .WithName("GetProject")
            .WithSummary("One featured project")
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapGet("/repositories", GetRepositories)
            .WithName("GetRepositories")
            .WithTags("Projects")
            .WithSummary("Public GitHub repositories")
            .WithDescription("Synchronized from GitHub: pinned first in pinned order, then most recently pushed.");
    }

    private static async Task<Ok<ApiResponse<IReadOnlyList<ProjectResponse>>>> GetProjects(
        IProjectService projects, TimeProvider time, CancellationToken cancellationToken) =>
        ApiResults.List(await projects.ListAsync(cancellationToken), time);

    private static async Task<Results<Ok<ApiResponse<ProjectResponse>>, ProblemHttpResult>> GetProject(
        string slug, IProjectService projects, TimeProvider time, CancellationToken cancellationToken)
    {
        var result = await projects.GetBySlugAsync(slug, cancellationToken);
        return result.IsSuccess ? ApiResults.Ok(result.Value, time) : ApiResults.Problem(result.Error);
    }

    private static async Task<Ok<ApiResponse<IReadOnlyList<RepositoryResponse>>>> GetRepositories(
        IRepositoryQueries repositories, TimeProvider time, CancellationToken cancellationToken) =>
        ApiResults.List(await repositories.GetRepositoriesAsync(cancellationToken), time);
}
