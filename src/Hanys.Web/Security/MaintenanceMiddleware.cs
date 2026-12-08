using System.Text.Encodings.Web;
using Hanys.Application.Features.Maintenance;
using Hanys.Contracts.Api;
using Hanys.Infrastructure.Identity;
using Hanys.Web.Api;
using Hanys.Web.Security.Authentication;
using Microsoft.AspNetCore.Mvc;

namespace Hanys.Web.Security;

/// <summary>
/// While maintenance mode is on, visitors get <c>503 Service Unavailable</c> with
/// <c>Retry-After</c>: a short HTML page, or problem details for the API. Search engines treat a
/// 503 as temporary and keep the site's ranking.
/// <para>Still reachable: the admin area and sign-in (so maintenance can be turned off), health
/// checks (so the container isn't restarted), static files and Blazor's own endpoints. Signed-in
/// admins see the whole site as usual, to check their work before reopening.</para>
/// </summary>
internal sealed class MaintenanceMiddleware(RequestDelegate next, MaintenanceState state)
{
    public const string RetryAfterSeconds = "300";

    private static readonly string[] AlwaysOpen =
        ["/admin", "/account", "/signin-github", "/health", "/_blazor", "/_framework", "/_content"];

    public async Task InvokeAsync(HttpContext context)
    {
        var status = state.Current;
        if (!status.IsEnabled || IsAlwaysOpen(context.Request) || context.User.IsInRole(HanysRoles.Admin))
        {
            await next(context);
            return;
        }

        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        context.Response.Headers.RetryAfter = RetryAfterSeconds;
        context.Response.Headers.CacheControl = "no-store";

        if (ApiVersions.IsApiRequest(context))
        {
            await WriteProblemAsync(context, status);
        }
        else
        {
            context.Response.ContentType = "text/html; charset=utf-8";
            await context.Response.WriteAsync(RenderPage(status.Message), context.RequestAborted);
        }
    }

    // Static files (anything with an extension) and the paths that must keep working.
    private static bool IsAlwaysOpen(HttpRequest request) =>
        AlwaysOpen.Any(path => request.Path.StartsWithSegments(path, StringComparison.OrdinalIgnoreCase))
        || Path.HasExtension(request.Path.Value);

    private static Task WriteProblemAsync(HttpContext context, MaintenanceStatus status)
    {
        var problem = new ProblemDetails
        {
            Status = StatusCodes.Status503ServiceUnavailable,
            Title = ApiProblems.TitleFor(StatusCodes.Status503ServiceUnavailable),
            Detail = status.Message ?? "Try again in a few minutes.",
            Instance = context.Request.Path,
        };
        problem.Extensions[ApiProblems.CodeKey] = ApiErrorCodes.Maintenance;
        problem.Extensions[ApiProblems.TraceIdKey] = context.TraceIdentifier;
        return context.Response.WriteAsJsonAsync(problem, (System.Text.Json.JsonSerializerOptions?)null, "application/problem+json", context.RequestAborted);
    }

    internal static string RenderPage(string? message)
    {
        var text = HtmlEncoder.Default.Encode(message ?? "We're making some improvements. Please check back in a few minutes.");
        return $$"""
            <!DOCTYPE html>
            <html lang="en">
            <head>
            <meta charset="utf-8" />
            <meta name="viewport" content="width=device-width, initial-scale=1" />
            <meta name="robots" content="noindex" />
            <title>Down for maintenance — Hanys</title>
            <style>
            body { margin: 0; min-height: 100vh; display: grid; place-items: center; font-family: "JetBrains Mono", "Cascadia Code", Consolas, monospace; background: #f2eee3; color: #22201b; }
            main { max-width: 460px; margin: 24px; padding: 36px; border: 1px solid #22201b; border-radius: 2px; background: #fbf9f3; box-shadow: 5px 5px 0 #22201b; }
            span { color: #207c57; font: 500 11px/1.4 ui-monospace, monospace; letter-spacing: 1.2px; text-transform: uppercase; }
            h1 { margin: 14px 0 10px; font-size: 26px; letter-spacing: -.6px; }
            p { margin: 0; color: #6b6555; line-height: 1.6; }
            @media (prefers-color-scheme: dark) { body { background: #0e1016; color: #e9e4d4; } main { background: #151821; border-color: #2c3142; box-shadow: 5px 5px 0 #05060a; } p { color: #9b98aa; } span { color: #8ce2b3; } }
            </style>
            </head>
            <body>
            <main>
            <span>503 / Maintenance</span>
            <h1>Back soon.</h1>
            <p>{{text}}</p>
            </main>
            </body>
            </html>
            """;
    }
}
