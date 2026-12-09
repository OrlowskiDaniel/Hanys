using System.Threading.RateLimiting;
using Hanys.Agent;
using Hanys.Agent.Docker;
using Hanys.Agent.Security;
using Hanys.Contracts.Agent;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

// The Hanys management agent: the only part of Hanys with Docker access. It runs next to Docker
// on a private network, accepts signed requests from the web app, and performs only the
// operations its allowlist permits. See docs/management-agent.md.

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(kestrel =>
{
    kestrel.AddServerHeader = false;
    kestrel.Limits.MaxRequestBodySize = 16 * 1024;
});

builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(options =>
{
    options.IncludeScopes = true;
    options.UseUtcTimestamp = true;
});

builder.Services.AddOptions<AgentOptions>()
    .BindConfiguration(AgentOptions.SectionName)
    .ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<AgentOptions>, AgentOptionsValidator>();
builder.Services.TryAddSingleton(TimeProvider.System);
// Seen nonces. Bounded, so even a flood of validly signed requests can't exhaust memory.
builder.Services.AddMemoryCache(cache => cache.SizeLimit = 100_000);
builder.Services.AddDockerEngine();
builder.Services.AddSingleton<RestartGuard>();
builder.Services.AddScoped<ContainerOperations>();

// Per client address, before the signature check, so guessing signatures is slow too.
builder.Services.AddRateLimiter(limiter =>
{
    limiter.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = context.RequestServices.GetRequiredService<IOptions<AgentOptions>>().Value.RequestsPerMinute,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
    limiter.OnRejected = (rejected, _) => new ValueTask(AgentResults.WriteAsync(rejected.HttpContext,
        StatusCodes.Status429TooManyRequests, AgentErrorCodes.RateLimited, "Too many requests."));
});

var app = builder.Build();

// Liveness for Docker's health check: unauthenticated, says nothing but "ok".
app.MapGet("/healthz", () => Results.Text("ok"));

app.UseWhen(context => !context.Request.Path.StartsWithSegments("/healthz"), signed =>
{
    signed.UseRateLimiter();
    signed.UseMiddleware<SignedRequestMiddleware>();
});

app.MapGet(AgentProtocol.ContainersPath, async (HttpContext context, ContainerOperations operations) =>
{
    var result = await operations.ListAsync(KeyId(context), ClientIp(context), context.RequestAborted);
    return result.Outcome == OperationOutcome.Succeeded
        ? Results.Ok(new AgentContainersResponse(result.Value!))
        : AgentResults.Error(result);
});

app.MapPost(AgentProtocol.ContainersPath + "/{name}/restart", async (string name, HttpContext context, ContainerOperations operations) =>
{
    var result = await operations.RestartAsync(name, KeyId(context), ClientIp(context), context.RequestAborted);
    return result.Outcome == OperationOutcome.Succeeded ? Results.Ok(result.Value) : AgentResults.Error(result);
});

// Everything else, signed or not, is a plain 404: there is nothing else here.
app.MapFallback((HttpContext context) =>
    AgentResults.WriteAsync(context, StatusCodes.Status404NotFound, "not_found", "Not found."));

await app.RunAsync();

static string KeyId(HttpContext context) => (string)context.Items[SignedRequestMiddleware.KeyIdItem]!;

static string? ClientIp(HttpContext context) => context.Connection.RemoteIpAddress?.ToString();

public partial class Program;

internal sealed class AgentOptionsValidator : IValidateOptions<AgentOptions>
{
    public ValidateOptionsResult Validate(string? name, AgentOptions options)
    {
        var errors = options.Validate().ToList();
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
