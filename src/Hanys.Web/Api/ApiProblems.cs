using Hanys.Contracts.Api;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace Hanys.Web.Api;

/// <summary>
/// Problem details (RFC 9457) for every API failure, including the ones no endpoint produces:
/// unknown routes and versions, wrong methods, and unhandled exceptions. Each carries a stable
/// <c>code</c> and a <c>traceId</c>.
/// </summary>
internal static class ApiProblems
{
    public const string CodeKey = "code";

    public const string TraceIdKey = "traceId";

    public static string TitleFor(int status) => status switch
    {
        StatusCodes.Status400BadRequest => "The request is invalid.",
        StatusCodes.Status404NotFound => "The resource was not found.",
        StatusCodes.Status405MethodNotAllowed => "The method is not allowed for this resource.",
        StatusCodes.Status409Conflict => "The request conflicts with the current state.",
        StatusCodes.Status429TooManyRequests => "Too many requests.",
        StatusCodes.Status503ServiceUnavailable => "The service is temporarily unavailable.",
        >= 500 => "An unexpected error occurred.",
        _ => "The request failed."
    };

    public static string CodeFor(int status) => status switch
    {
        StatusCodes.Status400BadRequest => ApiErrorCodes.BadRequest,
        StatusCodes.Status404NotFound => ApiErrorCodes.RouteNotFound,
        StatusCodes.Status405MethodNotAllowed => ApiErrorCodes.MethodNotAllowed,
        StatusCodes.Status429TooManyRequests => ApiErrorCodes.RateLimited,
        >= 500 => ApiErrorCodes.InternalError,
        _ => ApiErrorCodes.HttpError
    };

    /// <summary>Applied to every problem the app writes (API or not): fills in what's missing.</summary>
    public static void Customize(ProblemDetailsContext context)
    {
        var problem = context.ProblemDetails;
        problem.Extensions[TraceIdKey] = context.HttpContext.TraceIdentifier;

        if (!ApiVersions.IsApiRequest(context.HttpContext))
        {
            return;
        }

        var status = problem.Status ?? context.HttpContext.Response.StatusCode;
        problem.Extensions.TryAdd(CodeKey, CodeFor(status));
        problem.Instance ??= context.HttpContext.Request.Path;
    }

    /// <summary>
    /// Status code pages for <c>/api</c>: a response that ended with an error status and no body
    /// (no matching route, wrong method, a request that couldn't be bound) gets problem details.
    /// </summary>
    public static Task WriteStatusCodeProblemAsync(StatusCodeContext context) => WriteStatusCodeProblemAsync(context.HttpContext);

    /// <inheritdoc cref="WriteStatusCodeProblemAsync(StatusCodeContext)"/>
    public static async Task WriteStatusCodeProblemAsync(HttpContext http)
    {
        var status = http.Response.StatusCode;
        var problem = new ProblemDetails { Status = status, Title = TitleFor(status) };

        if (status == StatusCodes.Status404NotFound
            && ApiVersions.RequestedVersion(http.Request.Path) is { } version
            && !ApiVersions.IsSupported(version))
        {
            problem.Title = "The API version is not supported.";
            problem.Detail = $"API version '{version}' does not exist. Supported versions: {string.Join(", ", ApiVersions.Supported)}.";
            problem.Extensions[CodeKey] = ApiErrorCodes.UnsupportedApiVersion;
            problem.Extensions["supportedVersions"] = ApiVersions.Supported;
        }
        else if (status == StatusCodes.Status404NotFound)
        {
            problem.Detail = "No API endpoint exists at this path. See /api/docs for the available endpoints.";
        }

        var problems = http.RequestServices.GetRequiredService<IProblemDetailsService>();
        await problems.WriteAsync(new ProblemDetailsContext { HttpContext = http, ProblemDetails = problem });
    }
}
