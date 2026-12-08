using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Hanys.Application;
using Hanys.Application.Interfaces.Monitoring;
using Hanys.Infrastructure;
using Hanys.Infrastructure.Monitoring;
using Hanys.Infrastructure.Monitoring.Prometheus;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Hanys.IntegrationTests.Monitoring.Prometheus;

/// <summary>
/// The app against a real Prometheus instead of recorded responses: the deploy configuration
/// loads, the recording rules pass their promtool tests, every series the app queries is
/// produced by a rule, and the real client handles real answers (values, NaN, bad queries).
/// </summary>
[Collection(PrometheusCollection.Name)]
public sealed class PrometheusIntegrationTests(PrometheusFixture prometheus) : IAsyncLifetime
{
    private ServiceProvider _services = null!;
    private AsyncServiceScope _scope;

    public Task InitializeAsync()
    {
        _services = new ServiceCollection()
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Monitoring:Prometheus:BaseUrl"] = prometheus.BaseUrl.ToString(),
                ["ConnectionStrings:Hanys"] = "Host=unused",
            }).Build())
            .AddLogging()
            .AddApplication()
            .AddInfrastructure()
            .BuildServiceProvider(validateScopes: true);
        _scope = _services.CreateAsyncScope();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _scope.DisposeAsync();
        await _services.DisposeAsync();
    }

    private PrometheusClient Client => _scope.ServiceProvider.GetRequiredService<PrometheusClient>();

    [Fact]
    public async Task The_deploy_configuration_and_every_rule_group_load()
    {
        using var http = new HttpClient { BaseAddress = prometheus.BaseUrl };

        var rules = await http.GetFromJsonAsync<JsonElement>("api/v1/rules");

        var groups = rules.GetProperty("data").GetProperty("groups").EnumerateArray()
            .Select(group => $"{Path.GetFileName(group.GetProperty("file").GetString())}:{group.GetProperty("name").GetString()}")
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(["alerts.yml:availability", "alerts.yml:containers", "alerts.yml:host", "containers.yml:containers", "host.yml:host"], groups);
    }

    [Theory]
    [InlineData("host.test.yml")]
    [InlineData("containers.test.yml")]
    [InlineData("alerts.test.yml")]
    public async Task The_rule_unit_tests_pass_with_the_pinned_promtool(string testFile)
    {
        var result = await prometheus.Container.ExecAsync(["promtool", "test", "rules", "/etc/prometheus/tests/" + testFile]);

        Assert.True(result.ExitCode == 0, result.Stdout + result.Stderr);
    }

    [Fact]
    public async Task Every_series_the_app_queries_is_produced_by_a_recording_rule()
    {
        // Contract between PrometheusMonitoringService and deploy/prometheus/rules: renaming a
        // rule on one side only would silently empty the dashboard.
        using var http = new HttpClient { BaseAddress = prometheus.BaseUrl };
        var rules = await http.GetFromJsonAsync<JsonElement>("api/v1/rules?type=record");
        var recorded = rules.GetProperty("data").GetProperty("groups").EnumerateArray()
            .SelectMany(group => group.GetProperty("rules").EnumerateArray())
            .Select(rule => rule.GetProperty("name").GetString()!)
            .ToHashSet(StringComparer.Ordinal);

        var queried = QueriedSeries(PrometheusMonitoringService.HostQuery).Concat(QueriedSeries(PrometheusMonitoringService.ContainerQuery)).ToArray();

        Assert.NotEmpty(queried);
        Assert.All(queried, series => Assert.Contains(series, recorded));
    }

    [Fact]
    public async Task The_client_reads_a_real_instant_vector()
    {
        var samples = await Client.QueryAsync("""label_replace(vector(42.5), "host", "docker-host", "", "")""", CancellationToken.None);

        var sample = Assert.Single(samples);
        Assert.Equal(42.5, sample.Value);
        Assert.Equal("docker-host", sample.Labels["host"]);
        Assert.InRange(sample.Timestamp, DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddMinutes(5));
    }

    [Theory]
    [InlineData("vector(0) / 0")]
    [InlineData("vector(1) / 0")]
    [InlineData("vector(-1) / 0")]
    public async Task NaN_and_infinities_from_prometheus_become_missing_values(string promQl)
    {
        var sample = Assert.Single(await Client.QueryAsync(promQl, CancellationToken.None));

        Assert.Null(sample.Value);
    }

    [Fact]
    public async Task A_malformed_query_is_reported_as_a_rejected_query()
    {
        var exception = await Assert.ThrowsAsync<PrometheusQueryException>(() => Client.QueryAsync("sum(", CancellationToken.None));

        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
    }

    [Fact]
    public async Task The_real_queries_are_valid_promql_and_succeed_without_exporters()
    {
        // No Node Exporter or cAdvisor here: the queries must still parse and return nothing,
        // rather than fail, so a fresh install shows "no data" instead of an error.
        var monitoring = _scope.ServiceProvider.GetRequiredService<IMonitoringService>();

        var hosts = await monitoring.GetHostMetricsAsync();
        var containers = await monitoring.GetContainerMetricsAsync();

        Assert.True(hosts.IsSuccess, hosts.Error?.Code);
        Assert.True(containers.IsSuccess, containers.Error?.Code);
        Assert.Empty(hosts.Value);
        Assert.Empty(containers.Value);
    }

    [Fact]
    public async Task Prometheus_scrapes_itself_with_the_configured_host_label()
    {
        // The first scrape happens within one interval of start-up; wait for it rather than sleep.
        IReadOnlyList<PrometheusSample> samples = [];
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (samples.Count == 0 && DateTime.UtcNow < deadline)
        {
            samples = await Client.QueryAsync("""up{job="prometheus"}""", CancellationToken.None);
            if (samples.Count == 0)
            {
                await Task.Delay(500);
            }
        }

        var up = Assert.Single(samples);
        Assert.Equal(1, up.Value);
        Assert.Equal("prometheus", up.Labels["host"]);
    }

    // {__name__=~"instance:node_(a|b)"} -> instance:node_a, instance:node_b
    private static IEnumerable<string> QueriedSeries(string query)
    {
        var match = System.Text.RegularExpressions.Regex.Match(query, "\"(?<prefix>[^\"(]*)\\((?<names>[^)]*)\\)\"");
        Assert.True(match.Success, "Unexpected query shape: " + query);
        return match.Groups["names"].Value.Split('|').Select(name => match.Groups["prefix"].Value + name);
    }
}
