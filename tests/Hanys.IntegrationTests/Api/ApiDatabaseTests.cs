using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Hanys.Domain.Enums;
using Hanys.Infrastructure.Persistence;
using Hanys.IntegrationTests.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Hanys.IntegrationTests.Api;

/// <summary>The database-backed endpoints, through the real app against real PostgreSQL.</summary>
[Collection(PostgresCollection.Name)]
public sealed class ApiDatabaseTests(PostgresFixture postgres) : IAsyncLifetime
{
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;

    public Task InitializeAsync()
    {
        _factory = ApiFactory.Create(postgres.ConnectionString);
        _client = _factory.CreateClient(); // Starts the app, which applies migrations.
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    private async Task SeedAsync(Action<ApplicationDbContext> seed)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        seed(db);
        await db.SaveChangesAsync();
    }

    private async Task<JsonElement> DataAsync(string path)
    {
        var response = await _client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).Clone();
    }

    [Fact]
    public async Task Projects_are_listed_with_a_count_and_found_by_slug()
    {
        var project = TestData.Project();
        await SeedAsync(db => db.Projects.Add(project));

        var list = await DataAsync("/api/v1/projects");
        var one = (await DataAsync($"/api/v1/projects/{project.Slug.Value}")).GetProperty("data");

        Assert.Equal(list.GetProperty("data").GetArrayLength(), list.GetProperty("meta").GetProperty("count").GetInt32());
        Assert.Contains(list.GetProperty("data").EnumerateArray(), item => item.GetProperty("slug").GetString() == project.Slug.Value);
        Assert.Equal(project.Name, one.GetProperty("name").GetString());
    }

    [Fact]
    public async Task An_unknown_project_is_a_not_found_problem()
    {
        var response = await _client.GetAsync("/api/v1/projects/does-not-exist");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("project.not_found", problem.GetProperty("code").GetString());
        Assert.Equal("The resource was not found.", problem.GetProperty("title").GetString());
    }

    [Fact]
    public async Task Services_show_public_nodes_only()
    {
        var visible = TestData.Node("visible");
        visible.Classify(ServiceNodeKind.Service, isPublic: true);
        var hidden = TestData.Node("hidden");
        await SeedAsync(db => db.ServiceNodes.AddRange(visible, hidden));

        var overview = (await DataAsync("/api/v1/services")).GetProperty("data");
        var slugs = overview.GetProperty("services").EnumerateArray().Select(node => node.GetProperty("slug").GetString()).ToList();
        var hiddenResponse = await _client.GetAsync($"/api/v1/services/{hidden.Slug.Value}");

        Assert.Contains(visible.Slug.Value, slugs);
        Assert.DoesNotContain(hidden.Slug.Value, slugs);
        Assert.Equal(HttpStatusCode.NotFound, hiddenResponse.StatusCode);
        Assert.Equal("Service", (await DataAsync($"/api/v1/services/{visible.Slug.Value}")).GetProperty("data").GetProperty("kind").GetString());
    }

    [Fact]
    public async Task Service_history_uses_the_requested_window()
    {
        var node = TestData.Node("history");
        node.Classify(ServiceNodeKind.Service, isPublic: true);
        await SeedAsync(db => db.ServiceNodes.Add(node));

        var history = (await DataAsync($"/api/v1/services/{node.Slug.Value}/history?from=2026-11-30T00:00:00Z&to=2026-12-01T00:00:00Z"))
            .GetProperty("data");

        Assert.Equal(new DateTimeOffset(2026, 11, 30, 0, 0, 0, TimeSpan.Zero), history.GetProperty("fromUtc").GetDateTimeOffset());
        Assert.Equal(0, history.GetProperty("changes").GetArrayLength());
    }

    [Fact]
    public async Task Service_history_rejects_a_window_that_is_too_long()
    {
        var node = TestData.Node("long");
        node.Classify(ServiceNodeKind.Service, isPublic: true);
        await SeedAsync(db => db.ServiceNodes.Add(node));

        var response = await _client.GetAsync($"/api/v1/services/{node.Slug.Value}/history?from=2026-01-01&to=2026-12-01");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("validation_failed", problem.GetProperty("code").GetString());
        Assert.True(problem.GetProperty("errors").TryGetProperty("to", out _));
    }

    [Fact]
    public async Task Repositories_are_listed_even_before_the_first_sync()
    {
        var body = await DataAsync("/api/v1/repositories");

        Assert.Equal(JsonValueKind.Array, body.GetProperty("data").ValueKind);
        Assert.Equal(body.GetProperty("data").GetArrayLength(), body.GetProperty("meta").GetProperty("count").GetInt32());
    }
}
