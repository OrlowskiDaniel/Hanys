using System.Net;
using System.Text.Json;
using System.Web;
using Hanys.Application.Common;
using Hanys.Application.Interfaces.Monitoring;
using Hanys.Domain.ValueObjects;
using Hanys.Infrastructure.Monitoring;

namespace Hanys.IntegrationTests.Monitoring;

public sealed class PrometheusMonitoringServiceTests
{
    private static readonly DateTimeOffset T = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    /// <summary>A Prometheus instant-query response with the given series, in the real wire format.</summary>
    private static string Vector(params (string Metric, Dictionary<string, string> Labels, string Value)[] series) =>
        JsonSerializer.Serialize(new
        {
            status = "success",
            data = new
            {
                resultType = "vector",
                result = series.Select(s => new
                {
                    metric = new Dictionary<string, string>(s.Labels) { ["__name__"] = s.Metric },
                    value = new object[] { T.ToUnixTimeSeconds() + 0.5, s.Value }
                })
            }
        });

    private static readonly Dictionary<string, string> Node =
        new() { ["job"] = "node", ["instance"] = "node-exporter:9100", ["host"] = "docker-host" };

    private static Dictionary<string, string> Container(string name, string service = "app") => new()
    {
        ["job"] = "cadvisor", ["name"] = name, ["image"] = $"{name}:1",
        ["compose_project"] = "hanys", ["compose_service"] = service
    };

    // ---- Parsing real responses ------------------------------------------------------------

    [Fact]
    public async Task Host_metrics_are_read_from_a_real_prometheus_response()
    {
        var (services, monitoring) = MonitoringServiceFactory.Create(
            StubPrometheusHandler.Returning(StubPrometheusHandler.Fixture("host-metrics.json")));
        await using var _ = services;

        var host = Assert.Single((await monitoring.GetHostMetricsAsync()).Value);

        // Values from Fixtures/host-metrics.json, captured from the dev stack.
        Assert.Equal("docker-host", host.Host);
        Assert.Equal(16_728_838_144, host.Memory!.TotalBytes);
        Assert.Equal(1_663_131_648, host.Memory.UsedBytes);
        Assert.InRange(host.CpuUsage!.Value.Value, 0, 100);
        Assert.InRange(host.Disk!.UsedPercentage.Value, 0, 100);
        Assert.True(host.Uptime > TimeSpan.FromHours(1));
        Assert.Equal(TimeSpan.Zero, host.CollectedAtUtc.Offset);
    }

    [Fact]
    public async Task Container_metrics_are_read_from_a_real_prometheus_response()
    {
        var (services, monitoring) = MonitoringServiceFactory.Create(
            StubPrometheusHandler.Returning(StubPrometheusHandler.Fixture("container-metrics.json")));
        await using var _ = services;

        var containers = (await monitoring.GetContainerMetricsAsync()).Value;

        Assert.Equal(
            ["hanys-cadvisor", "hanys-grafana", "hanys-node-exporter", "hanys-postgres", "hanys-prometheus"],
            containers.Select(container => container.Name));
        Assert.All(containers, container =>
        {
            Assert.True(container.IsRunning);
            Assert.Equal(ContainerHealth.Healthy, container.Health);
            Assert.Equal("deploy", container.ComposeProject);
            Assert.NotNull(container.CpuCores);
            Assert.True(container.MemoryWorkingSetBytes > 0);
            Assert.Null(container.MemoryLimitBytes); // No dev container sets a limit.
        });
        Assert.Equal("postgres", containers.Single(container => container.Name == "hanys-postgres").ComposeService);
    }

    [Fact]
    public async Task Queries_are_sent_as_get_under_the_configured_base_path()
    {
        var stub = StubPrometheusHandler.Returning(Vector());
        var (services, monitoring) = MonitoringServiceFactory.Create(stub,
            new Dictionary<string, string?> { ["Monitoring:Prometheus:BaseUrl"] = "http://proxy.test/prometheus" });
        await using var _ = services;

        await monitoring.GetHostMetricsAsync();

        var request = Assert.Single(stub.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("/prometheus/api/v1/query", request.RequestUri!.AbsolutePath);
        Assert.Equal(PrometheusMonitoringService.HostQuery, HttpUtility.ParseQueryString(request.RequestUri.Query)["query"]);
    }

    // ---- Normalization edge cases ----------------------------------------------------------

    [Fact]
    public async Task NaN_and_infinite_samples_leave_a_gap_instead_of_failing_the_snapshot()
    {
        var (services, monitoring) = MonitoringServiceFactory.Create(StubPrometheusHandler.Returning(Vector(
            ("instance:node_cpu_utilisation:ratio", Node, "NaN"),
            ("instance:node_memory_used:bytes", Node, "1000"),
            ("instance:node_memory_total:bytes", Node, "+Inf"),
            ("instance:node_uptime:seconds", Node, "-Inf"))));
        await using var _ = services;

        var result = await monitoring.GetHostMetricsAsync();

        var host = Assert.Single(result.Value);
        Assert.Null(host.CpuUsage);
        Assert.Null(host.Memory);
        Assert.Null(host.Uptime);
    }

    [Fact]
    public async Task Stopped_containers_are_reported_without_resource_values()
    {
        var (services, monitoring) = MonitoringServiceFactory.Create(StubPrometheusHandler.Returning(Vector(
            ("container:running:bool", Container("db", "postgres"), "0"),
            ("container:last_seen_age:seconds", Container("db", "postgres"), "184.7"),
            ("container:health_state:value", Container("db", "postgres"), "1"))));
        await using var _ = services;

        var db = Assert.Single((await monitoring.GetContainerMetricsAsync()).Value);

        Assert.False(db.IsRunning);
        Assert.Equal(TimeSpan.FromSeconds(184), db.LastSeenAgo);
        Assert.Null(db.CpuCores);
        Assert.Null(db.MemoryWorkingSetBytes);
        Assert.Null(db.Uptime);
    }

    [Fact]
    public async Task Memory_limit_and_multi_core_cpu_are_kept()
    {
        var (services, monitoring) = MonitoringServiceFactory.Create(StubPrometheusHandler.Returning(Vector(
            ("container:running:bool", Container("worker"), "1"),
            ("container:cpu_usage:cores", Container("worker"), "1.906"),
            ("container:memory_working_set:bytes", Container("worker"), "2.10726912e+08"),
            ("container:memory_limit:bytes", Container("worker"), "536870912"),
            ("container:health_state:value", Container("worker"), "-1"))));
        await using var _ = services;

        var worker = Assert.Single((await monitoring.GetContainerMetricsAsync()).Value);

        Assert.Equal(1.906, worker.CpuCores);
        Assert.Equal(210_726_912, worker.MemoryWorkingSetBytes);
        Assert.Equal(536_870_912, worker.MemoryLimitBytes);
        Assert.Equal(ContainerHealth.NoHealthCheck, worker.Health);
    }

    [Fact]
    public async Task Out_of_range_and_missing_host_values_are_normalized()
    {
        // CPU a hair above 100% (rate noise); used memory read a moment after total, so it's
        // above it; disk total missing; uptime NaN.
        var (services, monitoring) = MonitoringServiceFactory.Create(StubPrometheusHandler.Returning(Vector(
            ("instance:node_cpu_utilisation:ratio", Node, "1.0000000002"),
            ("instance:node_memory_used:bytes", Node, "1050"),
            ("instance:node_memory_total:bytes", Node, "1000"),
            ("instance:node_disk_primary_used:bytes", Node, "500"),
            ("instance:node_uptime:seconds", Node, "NaN"))));
        await using var _ = services;

        var host = Assert.Single((await monitoring.GetHostMetricsAsync()).Value);

        Assert.Equal(Percentage.Create(100), host.CpuUsage);
        Assert.Equal(ResourceUsage.Create(1000, 1000), host.Memory);
        Assert.Null(host.Disk);
        Assert.Null(host.Uptime);
    }

    [Fact]
    public async Task Cpu_is_null_while_prometheus_is_still_warming_up()
    {
        var (services, monitoring) = MonitoringServiceFactory.Create(StubPrometheusHandler.Returning(Vector(
            ("instance:node_memory_used:bytes", Node, "250"),
            ("instance:node_memory_total:bytes", Node, "1000"))));
        await using var _ = services;

        var host = Assert.Single((await monitoring.GetHostMetricsAsync()).Value);

        Assert.Null(host.CpuUsage);
        Assert.Equal(Percentage.Create(25), host.Memory!.UsedPercentage);
    }

    [Fact]
    public async Task A_container_being_recreated_is_reported_once_and_running()
    {
        var (services, monitoring) = MonitoringServiceFactory.Create(StubPrometheusHandler.Returning(Vector(
            ("container:running:bool", Container("web"), "0"),
            ("container:running:bool", Container("web"), "1"),
            ("container:last_seen_age:seconds", Container("web"), "40"),
            ("container:last_seen_age:seconds", Container("web"), "2"))));
        await using var _ = services;

        var web = Assert.Single((await monitoring.GetContainerMetricsAsync()).Value);

        Assert.True(web.IsRunning);
    }

    [Fact]
    public async Task No_data_yet_is_an_empty_success_not_an_error()
    {
        var (services, monitoring) = MonitoringServiceFactory.Create(StubPrometheusHandler.Returning(Vector()));
        await using var _ = services;

        var hosts = await monitoring.GetHostMetricsAsync();

        Assert.True(hosts.IsSuccess);
        Assert.Empty(hosts.Value);
    }

    // ---- Failure handling and resilience ---------------------------------------------------

    [Fact]
    public async Task A_prometheus_error_is_unavailable_and_not_retried()
    {
        var stub = StubPrometheusHandler.Returning(StubPrometheusHandler.Fixture("bad-query.json"), HttpStatusCode.BadRequest);
        var (services, monitoring) = MonitoringServiceFactory.Create(stub);
        await using var _ = services;

        var result = await monitoring.GetHostMetricsAsync();

        Assert.Equal(ErrorType.Unavailable, result.Error!.Type);
        Assert.Equal(1, stub.Attempts); // A 400 won't succeed on retry.
    }

    [Fact]
    public async Task Transient_server_errors_are_retried()
    {
        var stub = new StubPrometheusHandler((_, attempt, _) => Task.FromResult(attempt < 3
            ? StubPrometheusHandler.Json("""{"status":"error","errorType":"unavailable","error":"starting"}""", HttpStatusCode.ServiceUnavailable)
            : StubPrometheusHandler.Json(Vector(("instance:node_memory_total:bytes", Node, "1000")))));
        var (services, monitoring) = MonitoringServiceFactory.Create(stub);
        await using var _ = services;

        var result = await monitoring.GetHostMetricsAsync();

        Assert.True(result.IsSuccess);
        Assert.Equal(3, stub.Attempts);
    }

    [Fact]
    public async Task An_unreachable_prometheus_is_unavailable_without_leaking_details()
    {
        var stub = new StubPrometheusHandler((_, _, _) =>
            throw new HttpRequestException("No connection could be made (prometheus.test:9090)"));
        var (services, monitoring) = MonitoringServiceFactory.Create(stub);
        await using var _ = services;

        var result = await monitoring.GetContainerMetricsAsync();

        Assert.Equal("monitoring.unavailable", result.Error!.Code);
        Assert.Equal(ErrorType.Unavailable, result.Error.Type);
        Assert.DoesNotContain("prometheus.test", result.Error.Message);
        Assert.Equal(3, stub.Attempts); // 1 attempt + 2 retries.
    }

    [Fact]
    public async Task A_hanging_prometheus_is_cut_off_by_the_total_timeout()
    {
        var stub = new StubPrometheusHandler(async (_, _, cancellationToken) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
            return StubPrometheusHandler.Json(Vector());
        });
        var (services, monitoring) = MonitoringServiceFactory.Create(stub, new Dictionary<string, string?>
        {
            ["Monitoring:Prometheus:AttemptTimeout"] = "00:00:00.200",
            ["Monitoring:Prometheus:TotalTimeout"] = "00:00:00.500",
        });
        await using var _ = services;
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        var result = await monitoring.GetHostMetricsAsync();

        Assert.Equal(ErrorType.Unavailable, result.Error!.Type);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5), $"took {stopwatch.Elapsed}");
    }

    [Fact]
    public async Task Repeated_failures_open_the_circuit_so_prometheus_is_not_hammered()
    {
        var stub = new StubPrometheusHandler((_, _, _) => throw new HttpRequestException("refused"));
        var (services, monitoring) = MonitoringServiceFactory.Create(stub);
        await using var _ = services;

        for (var i = 0; i < 3; i++)
        {
            await monitoring.GetHostMetricsAsync();
        }

        var attemptsWhenOpen = stub.Attempts;
        var result = await monitoring.GetHostMetricsAsync();

        Assert.Equal(ErrorType.Unavailable, result.Error!.Type);
        Assert.Equal(attemptsWhenOpen, stub.Attempts); // Failed fast: nothing reached Prometheus.
    }

    [Fact]
    public async Task Cancellation_by_the_caller_is_not_reported_as_unavailable()
    {
        var stub = new StubPrometheusHandler(async (_, _, cancellationToken) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
            return StubPrometheusHandler.Json(Vector());
        });
        var (services, monitoring) = MonitoringServiceFactory.Create(stub);
        await using var _ = services;
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => monitoring.GetHostMetricsAsync(cancellation.Token));
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(2), $"took {stopwatch.Elapsed}");
    }
}
