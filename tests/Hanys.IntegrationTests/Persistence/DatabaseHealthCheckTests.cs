using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Hanys.IntegrationTests.Persistence;

[Collection(PostgresCollection.Name)]
public sealed class DatabaseHealthCheckTests(PostgresFixture postgres)
{
    [Fact]
    public async Task Ready_endpoint_reports_healthy_database()
    {
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:Hanys", postgres.ConnectionString);
            builder.UseSetting("Database:ApplyMigrationsOnStartup", "true");
        });
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health/ready");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var database = body.RootElement.GetProperty("checks").EnumerateArray()
            .Single(check => check.GetProperty("name").GetString() == "database");
        Assert.Equal("Healthy", database.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Ready_endpoint_stays_up_when_prometheus_is_unreachable()
    {
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:Hanys", postgres.ConnectionString);
            // Nothing listens on port 9: Prometheus is "down".
            builder.UseSetting("Monitoring:Prometheus:BaseUrl", "http://127.0.0.1:9");
        });
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health/ready");

        // The portfolio works without monitoring, so the app must not be reported as down.
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var monitoring = body.RootElement.GetProperty("checks").EnumerateArray()
            .Single(check => check.GetProperty("name").GetString() == "monitoring");
        Assert.Equal("Degraded", monitoring.GetProperty("status").GetString());
        Assert.False(string.IsNullOrEmpty(monitoring.GetProperty("description").GetString()));
        Assert.Equal("Degraded", body.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public void Startup_fails_fast_without_a_connection_string()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:Hanys", "");
        });

        var exception = Record.Exception(() => factory.CreateClient());

        Assert.NotNull(exception);
        Assert.Contains("ConnectionStrings:Hanys", exception.ToString());
    }
}
