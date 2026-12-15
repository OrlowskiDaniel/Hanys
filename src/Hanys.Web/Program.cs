using Hanys.Application;
using Hanys.Infrastructure;
using Hanys.Infrastructure.Persistence;
using Hanys.Web;
using Hanys.Web.Api;
using Hanys.Web.Components;
using Hanys.Contracts.Realtime;
using Hanys.Web.Health;
using Hanys.Web.Realtime;
using Hanys.Web.Security;
using Hanys.Web.Security.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using System.Text.Json;

var builder = WebApplication.CreateBuilder(args);

// The résumé served by /api/v1/resume. Optional: without it the endpoint answers 404.
builder.Configuration.AddJsonFile("resume.json", optional: true, reloadOnChange: true);

// Don't announce the server software.
builder.WebHost.ConfigureKestrel(kestrel => kestrel.AddServerHeader = false);

builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(options =>
{
    options.IncludeScopes = true;
    options.UseUtcTimestamp = true;
});

builder.Services.AddApplication();
builder.Services.AddInfrastructure();
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents()
    // The blog editor sends the whole post body (up to BlogPost.ContentMaxLength characters) on
    // each keystroke. With the default 32 KB limit a long post would silently drop the circuit.
    // 512 KB covers 50,000 characters even when every one is JSON-escaped.
    .AddHubOptions(options => options.MaximumReceiveMessageSize = 512 * 1024);

// Live monitoring over SignalR. Options are set for this hub only.
builder.Services.AddSignalR()
    .AddHubOptions<MonitoringHub>(options =>
    {
        // Clients never send anything but protocol messages, so keep the inbound limit tiny.
        options.MaximumReceiveMessageSize = 4 * 1024;
        // Ping clients every 15s; drop a client that's been silent for 30s (about two missed pings).
        options.KeepAliveInterval = TimeSpan.FromSeconds(15);
        options.ClientTimeoutInterval = TimeSpan.FromSeconds(30);
        options.EnableDetailedErrors = false;
    });
builder.Services.AddSingleton<MonitoringConnections>();
builder.Services.AddSingleton<LiveMonitoringUpdates>();
builder.Services.AddSingleton<ILiveMonitoringUpdates>(services => services.GetRequiredService<LiveMonitoringUpdates>());
builder.Services.AddSingleton<TopologyUpdates>();
builder.Services.AddSingleton<ITopologyUpdates>(services => services.GetRequiredService<TopologyUpdates>());
builder.Services.AddHostedService<TopologyBroadcaster>();
builder.Services.AddHostedService<MonitoringBroadcaster>();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddProblemDetails(options => options.CustomizeProblemDetails = ApiProblems.Customize);
builder.Services.AddHanysApi();
builder.Services.AddHanysAuthentication();

// Keys that protect the sign-in and antiforgery cookies. By default they live in the user profile,
// which a container loses on every rebuild, signing everyone out. The container image sets this
// path and Compose mounts a volume on it. Not encrypted at rest: the volume must stay private.
var dataProtectionKeysPath = builder.Configuration["DataProtection:KeysPath"];
if (!string.IsNullOrWhiteSpace(dataProtectionKeysPath))
{
    builder.Services.AddDataProtection()
        .SetApplicationName("Hanys")
        .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionKeysPath));
}
builder.Services.AddHealthChecks()
    .AddCheck("self", () => HealthCheckResult.Healthy(), tags: ["live", "ready"])
    .AddDbContextCheck<ApplicationDbContext>("database", tags: ["ready"])
    // Degraded (still HTTP 200) when Prometheus is down: the portfolio works without it.
    .AddCheck<MonitoringHealthCheck>("monitoring", tags: ["ready"]);

var app = builder.Build();

// First, so rate limiting and logs see the real client address (from trusted proxies only).
app.UseTrustedForwardedHeaders();

app.UseExceptionHandler();
if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
// Inside the HTML status pages: for /api it writes problem details first, so they're skipped.
app.UseHanysApi();
app.UseHttpsRedirection();
// Before antiforgery, so tokens are tied to the signed-in user. Also guards everything under /admin.
app.UseHanysAuthentication();
// After authentication, so signed-in admins can still browse the site while it's closed.
app.UseMiddleware<MaintenanceMiddleware>();
app.UseAntiforgery();

app.MapHealthChecks("/health/live", CreateHealthCheckOptions("live"));
app.MapHealthChecks("/health/ready", CreateHealthCheckOptions("ready"));

app.MapHub<MonitoringHub>(MonitoringHubContract.Path);
app.MapHanysApi();
app.MapAccountEndpoints();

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
