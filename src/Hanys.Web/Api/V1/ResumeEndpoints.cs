using Hanys.Application.Features.Resume;
using Hanys.Contracts.Api;
using Hanys.Contracts.Responses;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Hanys.Web.Api.V1;

internal static class ResumeEndpoints
{
    public static void MapResumeEndpoints(this RouteGroupBuilder api) =>
        api.MapGet("/resume", GetResume)
            .WithName("GetResume")
            .WithTags("Resume")
            .WithSummary("Résumé")
            .WithDescription("Profile, links, skills, experience and education.")
            .ProducesProblem(StatusCodes.Status404NotFound);

    private static Results<Ok<ApiResponse<ResumeResponse>>, ProblemHttpResult> GetResume(IResumeQueries resume, TimeProvider time)
    {
        var result = resume.Get();
        return result.IsSuccess ? ApiResults.Ok(result.Value, time) : ApiResults.Problem(result.Error);
    }
}
