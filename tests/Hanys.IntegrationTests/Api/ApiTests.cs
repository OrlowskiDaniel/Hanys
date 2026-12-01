using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Hanys.Application.Features.Monitoring;
using Hanys.Application.Interfaces.Monitoring;
using Hanys.Domain.ValueObjects;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Hanys.IntegrationTests.Api;

/// <summary>
/// The public API's contract over real HTTP: the envelope, problem details for every kind of
/// failure, versioning and the OpenAPI document. None of these endpoints need the database.
/// </summary>
public sealed class ApiTests : IAsyncLifetime
{
    private readonly WebApplicationFactory<Program> _factory = ApiFactory.Create(settings: new Dictionary<string, string?>
    {
        ["Resume:Name"] = "Test Person",
        ["Resume:Headline"] = "Developer",
        ["Resume:Email"] = "test@example.com",
        ["Resume:Languages:0:Name"] = "Polish",
        ["Resume:Languages:0:Level"] = "Fluent",
        ["Resume:Links:0:Label"] = "GitHub",
        ["Resume:Links:0:Url"] = "https://github.com/example",
        ["Resume:Skills:0:Category"] = "Application",
        ["Resume:Skills:0:Items:0"] = "C#",
        ["Resume:Experience:0:Title"] = "Engineer",
        ["Resume:Experience:0:Organization"] = "Example Ltd",
        ["Resume:Experience:0:Start"] = "2024-09-01",
    });

    private HttpClient _client = null!;

    public Task InitializeAsync()
    {
        _client = _factory.CreateClient();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).Clone();

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await JsonAsync(response);
        Assert.Equal((int)status, problem.GetProperty("status").GetInt32());
        Assert.Equal(code, problem.GetProperty("code").GetString());
        Assert.False(string.IsNullOrEmpty(problem.GetProperty("traceId").GetString()));
        return problem;
    }

    [Fact]
    public async Task Status_is_wrapped_in_the_standard_envelope()
    {
        var response = await _client.GetAsync("/api/v1/status");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);
        Assert.Equal("v1", body.GetProperty("meta").GetProperty("apiVersion").GetString());
        Assert.True(body.GetProperty("meta").TryGetProperty("generatedAtUtc", out _));
        Assert.False(body.GetProperty("meta").TryGetProperty("count", out _));

        var data = body.GetProperty("data");
        Assert.Equal("Starting", data.GetProperty("status").GetString());
        Assert.Equal("Starting", data.GetProperty("monitoring").GetProperty("status").GetString());
        Assert.Equal("Disabled", data.GetProperty("repositories").GetProperty("status").GetString());
        Assert.True(data.GetProperty("services").TryGetProperty("counts", out _));
    }

    [Fact]
    public async Task Metrics_are_sanitized_like_the_live_feed()
    {
        _factory.Services.GetRequiredService<MonitoringState>().RecordSuccess(new MonitoringSnapshot(
            [new HostMetrics("docker-host", DateTimeOffset.UtcNow, Percentage.Create(42), ResourceUsage.Create(4, 16), ResourceUsage.Create(1, 2), TimeSpan.FromHours(1))],
            [
                new ContainerMetrics("web", "web:9.9.9", "secret-project", "web", true, ContainerHealth.Healthy, 0.5, 1024, null, TimeSpan.FromMinutes(1), TimeSpan.Zero, DateTimeOffset.UtcNow),
                new ContainerMetrics("vault", "vault:1.0", "secret-project", "vault", true, ContainerHealth.Healthy, 0.5, 1024, null, TimeSpan.FromMinutes(1), TimeSpan.Zero, DateTimeOffset.UtcNow),
            ],
            DateTimeOffset.UtcNow));

        var response = await _client.GetAsync("/api/v1/metrics");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var raw = await response.Content.ReadAsStringAsync();
        var data = JsonDocument.Parse(raw).RootElement.GetProperty("data");
        Assert.Equal("Healthy", data.GetProperty("status").GetString());
        Assert.Equal(42, data.GetProperty("hosts")[0].GetProperty("cpuPercent").GetDouble());
        Assert.Equal("web", Assert.Single(data.GetProperty("containers").EnumerateArray()).GetProperty("name").GetString());
        Assert.DoesNotContain("9.9.9", raw);
        Assert.DoesNotContain("secret-project", raw);
        Assert.DoesNotContain("vault", raw);
    }

    [Fact]
    public async Task Metrics_without_data_still_answer_with_a_status()
    {
        var response = await _client.GetAsync("/api/v1/metrics");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var data = (await JsonAsync(response)).GetProperty("data");
        Assert.Equal("Starting", data.GetProperty("status").GetString());
        Assert.Equal(0, data.GetProperty("hosts").GetArrayLength());
    }

    [Fact]
    public async Task Resume_comes_from_configuration()
    {
        var response = await _client.GetAsync("/api/v1/resume");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var data = (await JsonAsync(response)).GetProperty("data");
        Assert.Equal("Test Person", data.GetProperty("name").GetString());
        Assert.Equal("test@example.com", data.GetProperty("email").GetString());
        Assert.Equal("Fluent", data.GetProperty("languages")[0].GetProperty("level").GetString());
        Assert.Equal("https://github.com/example", data.GetProperty("links")[0].GetProperty("url").GetString());
        Assert.Equal("C#", data.GetProperty("skills")[0].GetProperty("items")[0].GetString());
        var job = data.GetProperty("experience")[0];
        Assert.Equal("2024-09-01", job.GetProperty("start").GetString());
        Assert.Equal(JsonValueKind.Null, job.GetProperty("end").ValueKind);
    }

    [Fact]
    public async Task Every_api_response_lists_the_supported_versions()
    {
        var ok = await _client.GetAsync("/api/v1/status");
        var missing = await _client.GetAsync("/api/v1/nothing-here");

        Assert.Equal("v1", Assert.Single(ok.Headers.GetValues("api-supported-versions")));
        Assert.Equal("v1", Assert.Single(missing.Headers.GetValues("api-supported-versions")));
    }

    [Fact]
    public async Task An_unknown_route_is_a_problem_not_an_html_page()
    {
        var problem = await ProblemAsync(await _client.GetAsync("/api/v1/nothing-here"), HttpStatusCode.NotFound, "route_not_found");

        Assert.Equal("/api/v1/nothing-here", problem.GetProperty("instance").GetString());
    }

    [Fact]
    public async Task An_unknown_version_names_the_supported_ones()
    {
        var problem = await ProblemAsync(await _client.GetAsync("/api/v2/status"), HttpStatusCode.NotFound, "api_version_unsupported");

        Assert.Equal("v1", Assert.Single(problem.GetProperty("supportedVersions").EnumerateArray()).GetString());
    }

    [Fact]
    public async Task A_write_to_a_read_only_endpoint_is_method_not_allowed()
    {
        await ProblemAsync(await _client.PostAsync("/api/v1/status", content: null), HttpStatusCode.MethodNotAllowed, "method_not_allowed");
    }

    [Fact]
    public async Task A_malformed_query_value_is_a_validation_problem_by_field()
    {
        var problem = await ProblemAsync(
            await _client.GetAsync("/api/v1/services/prometheus/history?from=yesterday&to=2026-12-01T00:00:00Z"),
            HttpStatusCode.BadRequest,
            "validation_failed");

        var errors = problem.GetProperty("errors");
        Assert.True(errors.TryGetProperty("from", out _));
        Assert.False(errors.TryGetProperty("to", out _));
    }

    [Fact]
    public async Task Pages_outside_the_api_keep_the_html_not_found_page()
    {
        var response = await _client.GetAsync("/no-such-page");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task The_openapi_document_describes_only_the_v1_api()
    {
        var response = await _client.GetAsync("/api/openapi/v1.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var document = await JsonAsync(response);
        Assert.Equal("Hanys API", document.GetProperty("info").GetProperty("title").GetString());
        var paths = document.GetProperty("paths").EnumerateObject().Select(path => path.Name).ToList();
        Assert.Equal(
            [
                "/api/v1/metrics",
                "/api/v1/projects",
                "/api/v1/projects/{slug}",
                "/api/v1/repositories",
                "/api/v1/resume",
                "/api/v1/services",
                "/api/v1/services/{slug}",
                "/api/v1/services/{slug}/history",
                "/api/v1/status",
            ],
            paths.Order(StringComparer.Ordinal));
        Assert.DoesNotContain(paths, path => path.StartsWith("/health", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_api_reference_page_is_served()
    {
        var response = await _client.GetAsync("/api/docs");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
    }
}

/// <summary>With no résumé configured, the endpoint says so instead of returning an empty one.</summary>
public sealed class ApiResumeNotConfiguredTests
{
    [Fact]
    public async Task Missing_resume_is_not_found()
    {
        await using var factory = ApiFactory.Create(settings: new Dictionary<string, string?> { ["Resume:Name"] = "" });

        var response = await factory.CreateClient().GetAsync("/api/v1/resume");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("resume.not_found", problem.GetProperty("code").GetString());
    }
}
