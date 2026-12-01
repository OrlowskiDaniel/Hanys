using System.Globalization;
using Hanys.Contracts.Agent;

namespace Hanys.Agent;

internal static class AgentResults
{
    public static Task WriteAsync(HttpContext context, int status, string code, string message)
    {
        context.Response.StatusCode = status;
        context.Response.Headers.CacheControl = "no-store";
        return context.Response.WriteAsJsonAsync(new AgentErrorResponse(code, message), context.RequestAborted);
    }

    public static IResult Error<T>(OperationResult<T> result)
    {
        var (status, code, message) = result.Outcome switch
        {
            OperationOutcome.InvalidName => (400, AgentErrorCodes.InvalidName, "That isn't a valid container name."),
            OperationOutcome.NotAllowed => (403, AgentErrorCodes.NotAllowed, "That operation isn't allowed on that container."),
            OperationOutcome.NotFound => (404, AgentErrorCodes.NotFound, "No container has that name."),
            OperationOutcome.Busy => (409, AgentErrorCodes.Busy, "Another operation is in progress."),
            OperationOutcome.CoolingDown => (429, AgentErrorCodes.CoolingDown, "That container was restarted recently."),
            OperationOutcome.DockerUnavailable => (503, AgentErrorCodes.DockerUnavailable, "Docker could not be reached."),
            _ => (502, AgentErrorCodes.DockerFailed, "Docker reported an error.")
        };

        return new ErrorResult(status, new AgentErrorResponse(code, message), result.RetryAfter);
    }

    private sealed class ErrorResult(int status, AgentErrorResponse body, TimeSpan? retryAfter) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            if (retryAfter is { } wait)
            {
                httpContext.Response.Headers.RetryAfter = Math.Ceiling(wait.TotalSeconds).ToString(CultureInfo.InvariantCulture);
            }

            return WriteAsync(httpContext, status, body.Code, body.Message);
        }
    }
}
