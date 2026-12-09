using Hanys.Web.Api;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using System.Text.Json;

namespace Hanys.Web;

public sealed class GlobalExceptionHandler(
    ILogger<GlobalExceptionHandler> logger,
    IProblemDetailsService problemDetailsService) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        // A request the framework couldn't read (e.g. a malformed route or query value; thrown
        // rather than answered in Development) is the client's mistake, not a server error.
        var status = StatusCodes.Status500InternalServerError;
        if (exception is BadHttpRequestException badRequest)
        {
            status = badRequest.StatusCode;
            logger.LogWarning(exception, "Bad request to {RequestPath}", httpContext.Request.Path);
        }
        else
        {
            logger.LogError(exception, "Unhandled exception while processing {RequestPath}", httpContext.Request.Path);
        }

        httpContext.Response.StatusCode = status;

        var problemDetails = new ProblemDetails
        {
            Status = status,
            Title = ApiProblems.TitleFor(status),
            Instance = httpContext.Request.Path
        };
        problemDetails.Extensions[ApiProblems.TraceIdKey] = httpContext.TraceIdentifier;

        var written = await problemDetailsService.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = problemDetails
        });

        if (written)
        {
            return true;
        }

        httpContext.Response.ContentType = "application/problem+json";
        await JsonSerializer.SerializeAsync(
            httpContext.Response.Body,
            problemDetails,
            JsonSerializerOptions.Web,
            cancellationToken);
        return true;
    }
}
