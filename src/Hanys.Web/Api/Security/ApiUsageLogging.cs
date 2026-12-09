using System.Diagnostics;

namespace Hanys.Web.Api.Security;

/// <summary>
/// One structured log line per API request: method, route, status, duration and the client's
/// anonymized network. The message uses the route template (<c>/api/v1/services/{slug}</c>), so
/// usage can be grouped per endpoint; requests that matched nothing show a short, cut-off path
/// (useful to spot scanning). Query strings are never logged. (ASP.NET's own request scope
/// still attaches the path, without the query, to every log line of the request.)
/// </summary>
internal sealed partial class ApiUsageLogging(ILogger<ApiUsageLogging> logger)
{
    private const int MaxLoggedPathLength = 100;

    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        var started = Stopwatch.GetTimestamp();
        var failed = false;
        try
        {
            await next(context);
        }
        catch
        {
            // The exception handler further out turns this into a 500; log it as one.
            failed = true;
            throw;
        }
        finally
        {
            Log(context, failed ? StatusCodes.Status500InternalServerError : context.Response.StatusCode, Stopwatch.GetElapsedTime(started));
        }
    }

    private void Log(HttpContext context, int status, TimeSpan elapsed)
    {
        var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText;
        var client = ClientAddress.Anonymized(context.Connection.RemoteIpAddress);
        var elapsedMs = Math.Round(elapsed.TotalMilliseconds, 1);

        if (route is null)
        {
            var path = context.Request.Path.Value ?? string.Empty;
            route = "(unmatched) " + (path.Length > MaxLoggedPathLength ? path[..MaxLoggedPathLength] + "…" : path);
        }

        if (status == StatusCodes.Status429TooManyRequests)
        {
            RateLimited(context.Request.Method, route, client);
        }
        else
        {
            Request(context.Request.Method, route, status, elapsedMs, client);
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information,
        Message = "API {Method} {Route} answered {StatusCode} in {ElapsedMs} ms for {ClientNetwork}")]
    private partial void Request(string method, string route, int statusCode, double elapsedMs, string clientNetwork);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning,
        Message = "API {Method} {Route} rate-limited for {ClientNetwork}")]
    private partial void RateLimited(string method, string route, string clientNetwork);
}
