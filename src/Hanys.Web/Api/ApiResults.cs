using Hanys.Application.Common;
using Hanys.Contracts.Api;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace Hanys.Web.Api;

/// <summary>
/// Builds API responses, so every endpoint answers the same way: <see cref="ApiResponse{T}"/>
/// on success, problem details with a stable <c>code</c> on failure.
/// </summary>
internal static class ApiResults
{
    public static Ok<ApiResponse<T>> Ok<T>(T data, TimeProvider time, string version = ApiVersions.V1) =>
        TypedResults.Ok(new ApiResponse<T>(data, new ApiMeta(version, time.GetUtcNow())));

    public static Ok<ApiResponse<IReadOnlyList<T>>> List<T>(IReadOnlyList<T> items, TimeProvider time, string version = ApiVersions.V1) =>
        TypedResults.Ok(new ApiResponse<IReadOnlyList<T>>(items, new ApiMeta(version, time.GetUtcNow(), items.Count)));

    /// <summary>Maps an application <see cref="Error"/> to its HTTP problem response.</summary>
    public static ProblemHttpResult Problem(Error error)
    {
        var status = error.Type switch
        {
            ErrorType.Validation => StatusCodes.Status400BadRequest,
            ErrorType.NotFound => StatusCodes.Status404NotFound,
            ErrorType.Conflict => StatusCodes.Status409Conflict,
            ErrorType.Unavailable => StatusCodes.Status503ServiceUnavailable,
            _ => StatusCodes.Status500InternalServerError
        };

        ProblemDetails problem = error.Fields is { Count: > 0 } fields
            ? new HttpValidationProblemDetails(fields.ToDictionary(pair => pair.Key, pair => pair.Value))
            : new ProblemDetails();
        problem.Status = status;
        problem.Title = ApiProblems.TitleFor(status);
        problem.Detail = error.Message;
        problem.Extensions[ApiProblems.CodeKey] = error.Code;

        return TypedResults.Problem(problem);
    }

    /// <summary>A 400 for query values that couldn't be read, in the same shape as a validation error.</summary>
    public static ProblemHttpResult Invalid(IReadOnlyDictionary<string, string[]> fields) => Problem(Error.Validation(fields));
}
