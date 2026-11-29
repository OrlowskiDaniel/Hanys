using Hanys.Application;
using Hanys.Infrastructure;
using Hanys.Infrastructure.Persistence;
using Hanys.Web;
using Hanys.Web.Components;
using Hanys.Web.Health;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using System.Text.Json;

var builder = WebApplication.CreateBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(options =>
{
    options.IncludeScopes = true;
    options.UseUtcTimestamp = true;
});

builder.Services.AddApplication();
builder.Services.AddInfrastructure();
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddProblemDetails(options =>
{
    options.CustomizeProblemDetails = context =>
        context.ProblemDetails.Extensions["traceId"] = context.HttpContext.TraceIdentifier;
});
builder.Services.AddHealthChecks()
    .AddCheck("self", () => HealthCheckResult.Healthy(), tags: ["live", "ready"])
    .AddDbContextCheck<ApplicationDbContext>("database", tags: ["ready"])
    // Degraded (still HTTP 200) when Prometheus is down: the portfolio works without it.
    .AddCheck<MonitoringHealthCheck>("monitoring", tags: ["ready"]);

var app = builder.Build();

app.UseExceptionHandler();
if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();
app.UseAntiforgery();

app.MapHealthChecks("/health/live", CreateHealthCheckOptions("live"));
app.MapHealthChecks("/health/ready", CreateHealthCheckOptions("ready"));

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

await app.Services.InitializeDatabaseAsync();

await app.RunAsync();

static HealthCheckOptions CreateHealthCheckOptions(string tag) => new()
{
    Predicate = check => check.Tags.Contains(tag),
    ResponseWriter = WriteHealthCheckResponse
};

static Task WriteHealthCheckResponse(HttpContext context, HealthReport report)
{
    context.Response.ContentType = "application/json";
    return context.Response.WriteAsJsonAsync(new
    {
        status = report.Status.ToString(),
        checks = report.Entries.Select(entry => new
        {
            name = entry.Key,
            status = entry.Value.Status.ToString(),
            description = entry.Value.Description,
            durationMs = entry.Value.Duration.TotalMilliseconds
        })
    }, JsonSerializerOptions.Web);
}
