using Hanys.Application.Features.Resume;
using Hanys.Web.Api.V1;
using Microsoft.Extensions.Options;
using Scalar.AspNetCore;

namespace Hanys.Web.Api;

/// <summary>
/// The public, read-only REST API under <c>/api/v1</c>, its OpenAPI document
/// (<c>/openapi/v1.json</c>) and the interactive reference (<c>/api/docs</c>).
/// </summary>
internal static class ApiEndpoints
{
    public const string DocsPath = "/api/docs";

    public static IServiceCollection AddHanysApi(this IServiceCollection services)
    {
        services.AddOptions<ResumeOptions>()
            .BindConfiguration(ResumeOptions.SectionName)
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<ResumeOptions>>(new ResumeOptionsValidator());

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
                    "with a stable `code` and a `traceId`; validation failures add `errors` by field.";
                return Task.CompletedTask;
            });
        });

        return services;
    }

    /// <summary>
    /// API-only middleware: the supported-versions header, and problem details for error
    /// statuses that have no body (unknown route or version, wrong method). Register it after
    /// (inside) the app's HTML status code pages: those skip a response that already has a body.
    /// </summary>
    public static IApplicationBuilder UseHanysApi(this IApplicationBuilder app) =>
        app.UseWhen(ApiVersions.IsApiRequest, api =>
        {
            api.Use((context, next) =>
            {
                context.Response.Headers[ApiVersions.SupportedVersionsHeader] = string.Join(", ", ApiVersions.Supported);
                return next(context);
            });
            api.UseStatusCodePages(ApiProblems.WriteStatusCodeProblemAsync);
        });

    public static IEndpointRouteBuilder MapHanysApi(this IEndpointRouteBuilder endpoints)
    {
        var v1 = endpoints.MapGroup($"{ApiVersions.RoutePrefix}/{ApiVersions.V1}")
            .WithGroupName(ApiVersions.V1)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        v1.MapStatusEndpoints();
        v1.MapMetricsEndpoints();
        v1.MapServicesEndpoints();
        v1.MapProjectsEndpoints();
        v1.MapResumeEndpoints();

        endpoints.MapOpenApi();
        endpoints.MapScalarApiReference(DocsPath, options => options
            .WithTitle("Hanys API")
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
