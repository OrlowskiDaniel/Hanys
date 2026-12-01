using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Hanys.Application.Features.Monitoring;
using Hanys.Application.Interfaces.Monitoring;
using Hanys.Domain.ValueObjects;
using Hanys.Web.Api.Security;
using Hanys.Web.Security;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Hanys.IntegrationTests.Api;

/// <summary>Rate limiting, input validation, read-only enforcement, safe errors and leak checks.</summary>
public sealed class ApiSecurityTests : IAsyncLifetime
{
    private readonly LogCollector _logs = new();
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;

    public Task InitializeAsync()
    {
        _factory = ApiFactory.Create(
            settings: new Dictionary<string, string?> { ["Resume:Name"] = "Test Person", ["Resume:Headline"] = "Developer" },
            services: services => services.AddSingleton<ILoggerProvider>(_logs));
        _client = _factory.CreateClient();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = (await response.Content.ReadFromJsonAsync<JsonElement>()).Clone();
        Assert.Equal(code, problem.GetProperty("code").GetString());
        return problem;
    }

    // ---- Read-only ----

    [Theory]
    [InlineData("POST", "/api/v1/status")]
    [InlineData("PUT", "/api/v1/projects/hanys")]
    [InlineData("DELETE", "/api/v1/services/prometheus")]
    [InlineData("PATCH", "/api/v1/resume")]
    [InlineData("POST", "/api/v1/does-not-exist")]
    [InlineData("OPTIONS", "/api/v1/status")]
    public async Task Every_write_is_refused(string method, string path)
    {
        var response = await _client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path) { Content = new StringContent("{}") });

        await ProblemAsync(response, HttpStatusCode.MethodNotAllowed, "method_not_allowed");
        Assert.Equal("GET", string.Join(",", response.Content.Headers.Allow));
    }

    [Fact]
    public void Every_api_endpoint_only_handles_GET()
    {
        var endpoints = _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText?.StartsWith("/api", StringComparison.OrdinalIgnoreCase) == true)
            .ToList();

        Assert.NotEmpty(endpoints);
        Assert.All(endpoints, endpoint =>
        {
            var methods = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods;
            Assert.True(methods is ["GET"], $"{endpoint.RoutePattern.RawText} accepts {string.Join(", ", methods ?? ["any method"])}.");
        });
    }

    // ---- Parameter validation ----

    [Fact]
    public async Task An_unknown_query_parameter_is_rejected_not_ignored()
    {
        var problem = await ProblemAsync(
            await _client.GetAsync("/api/v1/services/prometheus/history?form=2026-01-01"), HttpStatusCode.BadRequest, "validation_failed");

        var message = problem.GetProperty("errors").GetProperty("form")[0].GetString();
        Assert.Contains("Accepted: from, to.", message);
    }

    [Fact]
    public async Task Endpoints_without_parameters_reject_any()
    {
        var problem = await ProblemAsync(await _client.GetAsync("/api/v1/status?verbose=true"), HttpStatusCode.BadRequest, "validation_failed");

        Assert.Contains("takes none", problem.GetProperty("errors").GetProperty("verbose")[0].GetString());
    }

    [Fact]
    public async Task A_repeated_parameter_is_rejected()
    {
        var problem = await ProblemAsync(
            await _client.GetAsync("/api/v1/services/prometheus/history?from=2026-01-01&from=2026-02-01"), HttpStatusCode.BadRequest, "validation_failed");

        Assert.True(problem.GetProperty("errors").TryGetProperty("from", out _));
    }

    [Fact]
    public async Task An_overlong_value_is_rejected()
    {
        var problem = await ProblemAsync(
            await _client.GetAsync($"/api/v1/services/prometheus/history?to={new string('9', 500)}"), HttpStatusCode.BadRequest, "validation_failed");

        Assert.Contains("at most 64", problem.GetProperty("errors").GetProperty("to")[0].GetString());
    }

    [Theory]
    [InlineData("/api/v1/projects/bad_slug!")]
    [InlineData("/api/v1/services/--")]
    [InlineData("/api/v1/services/a%20b/history")]
    public async Task A_malformed_slug_is_rejected_before_any_lookup(string path)
    {
        var problem = await ProblemAsync(await _client.GetAsync(path), HttpStatusCode.BadRequest, "validation_failed");

        Assert.True(problem.GetProperty("errors").TryGetProperty("slug", out _));
    }

    [Fact]
    public async Task Hostile_parameter_names_are_not_echoed()
    {
        var response = await _client.GetAsync("/api/v1/status?%3Cscript%3Ealert(1)%3C%2Fscript%3E=1");
        var raw = await response.Content.ReadAsStringAsync();

        await ProblemAsync(response, HttpStatusCode.BadRequest, "validation_failed");
        Assert.DoesNotContain("script", raw, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"query\"", raw);
    }

    // ---- Safe errors and leaks ----

    [Fact]
    public async Task Api_responses_are_not_cached_or_sniffed()
    {
        foreach (var path in new[] { "/api/v1/status", "/api/v1/nothing" })
        {
            var response = await _client.GetAsync(path);
            Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
            Assert.True(response.Headers.CacheControl?.NoStore, path);
        }
    }

    [Fact]
    public async Task The_openapi_document_names_no_server()
    {
        var document = await _client.GetFromJsonAsync<JsonElement>("/api/openapi/v1.json");

        Assert.False(document.TryGetProperty("servers", out var servers) && servers.GetArrayLength() > 0);
    }

    [Fact]
    public async Task No_public_response_reveals_internal_details()
    {
        // Internal-looking data the sanitizer must drop: image tags, Compose project, private containers.
        _factory.Services.GetRequiredService<MonitoringState>().RecordSuccess(new MonitoringSnapshot(
            [new HostMetrics("docker-host", DateTimeOffset.UtcNow, Percentage.Create(5), ResourceUsage.Create(4, 16), ResourceUsage.Create(1, 2), TimeSpan.FromHours(1))],
            [
                new ContainerMetrics("web", "registry.internal:5000/web:9.9.9", "secret-project", "web", true, ContainerHealth.Healthy, 0.5, 1024, null, TimeSpan.FromMinutes(1), TimeSpan.Zero, DateTimeOffset.UtcNow),
                new ContainerMetrics("vaultwarden", "vaultwarden:1.0", "secret-project", "vaultwarden", true, ContainerHealth.Healthy, 0.5, 1024, null, TimeSpan.FromMinutes(1), TimeSpan.Zero, DateTimeOffset.UtcNow),
            ],
            DateTimeOffset.UtcNow));

        string[] paths =
        [
            "/api/v1/status", "/api/v1/metrics", "/api/v1/resume", "/api/openapi/v1.json",
            "/api/v1/nothing", "/api/v2/status", "/api/v1/status?x=1", "/api/v1/projects/bad_slug!",
        ];
        // Service-check URLs from appsettings.json, image and project names, and framework internals.
        string[] forbidden =
        [
            "127.0.0.1", "localhost", ":9090", "15432", "registry.internal", "9.9.9", "secret-project", "vaultwarden",
            "Exception", "StackTrace", "Npgsql", "Microsoft.", "System.", "Host=",
        ];

        foreach (var path in paths)
        {
            var raw = await (await _client.GetAsync(path)).Content.ReadAsStringAsync();
            foreach (var text in forbidden)
            {
                Assert.False(raw.Contains(text, StringComparison.OrdinalIgnoreCase), $"{path} contains '{text}'.");
            }
        }
    }

    // ---- Usage logging ----

    [Fact]
    public async Task Each_request_is_logged_by_route_without_visitor_input()
    {
        await _client.GetAsync("/api/v1/services/some-secret-slug/history?from=2026-01-01");
        await _client.GetAsync("/api/v1/nothing-here");

        var lines = _logs.Messages(typeof(ApiUsageLogging).FullName!);
        Assert.Contains(lines, line => line.Contains("GET /api/v1/services/{slug}/history answered", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("(unmatched) /api/v1/nothing-here answered 404", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, line => line.Contains("some-secret-slug", StringComparison.Ordinal) || line.Contains("2026-01-01", StringComparison.Ordinal));
    }

    private sealed class LogCollector : ILoggerProvider
    {
        private readonly ConcurrentQueue<(string Category, string Message)> _entries = new();

        public IReadOnlyList<string> Messages(string category) =>
            _entries.Where(entry => entry.Category == category).Select(entry => entry.Message).ToList();

        public ILogger CreateLogger(string categoryName) => new Logger(categoryName, _entries);

        public void Dispose()
        {
        }

        private sealed class Logger(string category, ConcurrentQueue<(string, string)> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                entries.Enqueue((category, formatter(state, exception)));
        }
    }
}

/// <summary>The rate limit, on an app with a tiny limit.</summary>
public sealed class ApiRateLimitTests : IAsyncLifetime
{
    private readonly WebApplicationFactory<Program> _factory = ApiFactory.Create(settings: new Dictionary<string, string?>
    {
        ["Api:RateLimiting:PermitLimit"] = "3",
        ["Api:RateLimiting:Window"] = "00:10:00",
        ["Api:RateLimiting:SegmentsPerWindow"] = "1",
    });

    private HttpClient _client = null!;

    public Task InitializeAsync()
    {
        _client = _factory.CreateClient();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    [Fact]
    public async Task Requests_over_the_limit_get_429_with_retry_after()
    {
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/api/v1/status")).StatusCode);
        }

        var response = await _client.GetAsync("/api/v1/status");

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("rate_limited", problem.GetProperty("code").GetString());
        Assert.True(response.Headers.RetryAfter?.Delta > TimeSpan.Zero);
        Assert.True(problem.GetProperty("retryAfterSeconds").GetInt32() > 0);
    }

    [Fact]
    public async Task Probing_unknown_paths_counts_against_the_limit()
    {
        for (var i = 0; i < 3; i++)
        {
            await _client.GetAsync($"/api/v1/probe-{i}");
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await _client.GetAsync("/api/v1/status")).StatusCode);
    }

    [Fact]
    public async Task A_forged_forwarded_header_does_not_get_a_fresh_limit()
    {
        for (var i = 0; i < 3; i++)
        {
            await _client.GetAsync("/api/v1/status");
        }

        var forged = new HttpRequestMessage(HttpMethod.Get, "/api/v1/status");
        forged.Headers.Add("X-Forwarded-For", "198.51.100.7");

        Assert.Equal(HttpStatusCode.TooManyRequests, (await _client.SendAsync(forged)).StatusCode);
    }

    [Fact]
    public async Task Pages_outside_the_api_are_not_limited()
    {
        for (var i = 0; i < 4; i++)
        {
            await _client.GetAsync("/api/v1/status");
        }

        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/health/live")).StatusCode);
    }
}

/// <summary>An unexpected failure, even in Development, says nothing about why.</summary>
public sealed class ApiUnhandledErrorTests
{
    [Theory]
    [InlineData("Testing")]
    [InlineData("Development")]
    public async Task A_database_failure_is_a_generic_500(string environment)
    {
        // The database host can't be resolved, so the projects query throws.
        await using var factory = ApiFactory.Create(
            connectionString: "Host=hanys-db.invalid;Timeout=2",
            settings: new Dictionary<string, string?> { ["Database:ApplyMigrationsOnStartup"] = "false" },
            environment: environment);

        var response = await factory.CreateClient().GetAsync("/api/v1/projects");
        var raw = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var problem = JsonDocument.Parse(raw).RootElement;
        Assert.Equal("internal_error", problem.GetProperty("code").GetString());
        Assert.Equal("An unexpected error occurred.", problem.GetProperty("title").GetString());
        Assert.False(problem.TryGetProperty("detail", out _));
        foreach (var text in new[] { "hanys-db", "Npgsql", "Exception", "   at " })
        {
            Assert.DoesNotContain(text, raw, StringComparison.Ordinal);
        }
    }
}

public sealed class ClientAddressTests
{
    [Theory]
    [InlineData("203.0.113.57", "203.0.113.0")]
    [InlineData("::ffff:203.0.113.57", "203.0.113.0")]
    [InlineData("2001:db8:abcd:12:34::1", "2001:db8:abcd::")]
    [InlineData(null, "unknown")]
    public void Logs_keep_only_the_network(string? address, string expected) =>
        Assert.Equal(expected, ClientAddress.Anonymized(address is null ? null : IPAddress.Parse(address)));

    [Fact]
    public void Proxy_settings_are_validated()
    {
        var options = new ReverseProxyOptions { KnownProxies = ["not-an-ip"], KnownNetworks = ["10.0.0.0/8", "10.0.0.0/99"] };

        Assert.Equal(2, options.Validate().Count());
        Assert.False(new ReverseProxyOptions().IsConfigured);
    }
}
