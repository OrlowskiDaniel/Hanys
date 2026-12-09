using Hanys.Application.Features.Resume;
using Hanys.Web.Api.Security;
using Hanys.Web.Api.V1;
using Microsoft.Extensions.Options;
using Scalar.AspNetCore;

namespace Hanys.Web.Api;

/// <summary>
/// The public, read-only REST API under <c>/api/v1</c>, its OpenAPI document
/// (<c>/api/openapi/v1.json</c>) and the interactive reference (<c>/api/docs</c>). All of it is
/// under <c>/api</c>, so one rate limit, one usage log and one set of error rules cover it.
/// </summary>
internal static class ApiEndpoints
{
    public const string DocsPath = "/api/docs";

    public const string OpenApiPattern = "/api/openapi/{documentName}.json";

    public static IServiceCollection AddHanysApi(this IServiceCollection services)
    {
        services.AddOptions<ResumeOptions>()
            .BindConfiguration(ResumeOptions.SectionName)
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<ResumeOptions>>(new ResumeOptionsValidator());

        services.AddApiRateLimiting();
        services.AddSingleton<ApiUsageLogging>();

        // One document per version; each holds only that version's endpoints (not Blazor pages,
        // health checks or the SignalR hub).
        services.AddOpenApi(ApiVersions.V1, options =>
        {
            options.ShouldInclude = description => description.GroupName == ApiVersions.V1;
            options.AddDocumentTransformer((document, _, _) =>
            {
                document.Info.Title = "Hanys API";
                document.Info.Version = ApiVersions.V1;
                document.Info.Description =
                    "Read-only public API for the Hanys portfolio and homelab: status, sanitized metrics, public " +
                    "services, projects and résumé.\n\n" +
                    "Successful responses are `{ \"data\": …, \"meta\": { \"apiVersion\", \"generatedAtUtc\", \"count\" } }` " +
                    "(`count` on lists only). Failures are RFC 9457 problem details (`application/problem+json`) " +
                    "with a stable `code` and a `traceId`; validation failures add `errors` by field.\n\n" +
                    "Requests are rate-limited per client (429 with `Retry-After` when exceeded). Endpoints accept " +
                    "only the query parameters they list.";
                // The generated server URL is whatever host the request reached: behind a proxy,
                // an internal address. Without it, clients use the URL the document came from.
                document.Servers?.Clear();
                return Task.CompletedTask;
            });
        });

        return services;
    }

    /// <summary>
    /// API-only middleware, outermost first:
    /// <list type="number">
    /// <item>response headers (supported versions, <c>nosniff</c>, <c>no-store</c>), set as the
    /// response starts so error responses get them too;</item>
    /// <item>the usage log, so it sees every outcome below, including 429s and 405s;</item>
    /// <item>problem details for error statuses with no body (unknown route or version);</item>
    /// <item>the rate limit, counting every request, even ones that match nothing;</item>
    /// <item>the read-only guard: anything but GET is refused before an endpoint can run.</item>
    /// </list>
    /// Register it after (inside) the app's HTML status code pages: those skip a response that
    /// already has a body.
    /// </summary>
    public static IApplicationBuilder UseHanysApi(this IApplicationBuilder app) =>
        app.UseWhen(ApiVersions.IsApiRequest, api =>
        {
            api.Use((context, next) =>
            {
                context.Response.OnStarting(() =>
                {
                    var headers = context.Response.Headers;
                    headers[ApiVersions.SupportedVersionsHeader] = string.Join(", ", ApiVersions.Supported);
                    headers.XContentTypeOptions = "nosniff";
                    // Live data and errors alike: nothing here should sit in a shared cache.
                    headers.CacheControl = "no-store";
                    return Task.CompletedTask;
                });
                return next(context);
            });
            api.Use(next => context => context.RequestServices.GetRequiredService<ApiUsageLogging>().InvokeAsync(context, next));
            api.UseStatusCodePages(ApiProblems.WriteStatusCodeProblemAsync);
            api.UseRateLimiter();
            api.Use(RejectWritesAsync);
        });

    /// <summary>The public API is read-only: a write is refused whatever path it targets.</summary>
    private static async Task RejectWritesAsync(HttpContext context, RequestDelegate next)
    {
        if (HttpMethods.IsGet(context.Request.Method))
        {
            await next(context);
            return;
        }

        context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
        context.Response.Headers.Allow = HttpMethods.Get;
        await ApiProblems.WriteStatusCodeProblemAsync(context);
    }

    public static IEndpointRouteBuilder MapHanysApi(this IEndpointRouteBuilder endpoints)
    {
        var v1 = endpoints.MapGroup($"{ApiVersions.RoutePrefix}/{ApiVersions.V1}")
            .WithGroupName(ApiVersions.V1)
            .AddEndpointFilter<ApiRequestValidation>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        v1.MapStatusEndpoints();
        v1.MapMetricsEndpoints();
        v1.MapServicesEndpoints();
        v1.MapProjectsEndpoints();
        v1.MapResumeEndpoints();

        endpoints.MapOpenApi(OpenApiPattern);
        endpoints.MapScalarApiReference(DocsPath, options => options
            .WithTitle("Hanys API")
            .WithOpenApiRoutePattern(OpenApiPattern)
            .AddDocument(ApiVersions.V1));

        return endpoints;
    }

    private sealed class ResumeOptionsValidator : IValidateOptions<ResumeOptions>
    {
        public ValidateOptionsResult Validate(string? name, ResumeOptions options)
        {
            var failures = options.Validate().ToList();
            return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
        }
    }
}
