using System.Net;
using System.Text.Json;
using Hanys.Application.Common;
using Hanys.Application.Interfaces.Monitoring;
using Hanys.Infrastructure.Monitoring.Prometheus;
using Microsoft.Extensions.Logging;
using Polly;

namespace Hanys.Infrastructure.Monitoring;

/// <summary>
/// <see cref="IMonitoringService"/> backed by the recording rules in deploy/prometheus/rules.
/// Each call is a single instant query that selects every rule series by name, so all values
/// in a snapshot come from the same evaluation.
/// </summary>
internal sealed partial class PrometheusMonitoringService(
    PrometheusClient prometheus,
    ILogger<PrometheusMonitoringService> logger) : IMonitoringService
{
    internal const string HostQuery =
        """{__name__=~"instance:node_(cpu_utilisation:ratio|memory_used:bytes|memory_total:bytes|disk_primary_used:bytes|disk_primary_total:bytes|uptime:seconds)"}""";

    internal const string ContainerQuery =
        """{__name__=~"container:(running:bool|health_state:value|cpu_usage:cores|memory_working_set:bytes|memory_limit:bytes|uptime:seconds|last_seen_age:seconds)"}""";

    private static readonly Error Unavailable =
        Error.Unavailable("monitoring.unavailable", "Infrastructure metrics are temporarily unavailable.");

    public async Task<Result<IReadOnlyList<HostMetrics>>> GetHostMetricsAsync(CancellationToken cancellationToken = default)
    {
        var samples = await QueryAsync(HostQuery, cancellationToken);
        if (samples is null)
        {
            return Unavailable;
        }

        // One host per scrape target. The "host" label is the friendly name.
        IReadOnlyList<HostMetrics> hosts = samples
            .GroupBy(sample => sample.Label("instance") ?? string.Empty)
            .Select(group =>
            {
                var values = ByMetric(group);
                return new HostMetrics(
                    Host: group.First().Label("host") ?? group.Key,
                    CollectedAtUtc: group.Max(sample => sample.Timestamp),
                    CpuUsage: MetricNormalizer.ToPercentage(values.GetValueOrDefault("instance:node_cpu_utilisation:ratio")),
                    Memory: MetricNormalizer.ToResourceUsage(
                        values.GetValueOrDefault("instance:node_memory_used:bytes"),
                        values.GetValueOrDefault("instance:node_memory_total:bytes")),
                    Disk: MetricNormalizer.ToResourceUsage(
                        values.GetValueOrDefault("instance:node_disk_primary_used:bytes"),
                        values.GetValueOrDefault("instance:node_disk_primary_total:bytes")),
                    Uptime: MetricNormalizer.ToDuration(values.GetValueOrDefault("instance:node_uptime:seconds")));
            })
            .OrderBy(host => host.Host, StringComparer.Ordinal)
            .ToList();

        return Result<IReadOnlyList<HostMetrics>>.Success(hosts);
    }

    public async Task<Result<IReadOnlyList<ContainerMetrics>>> GetContainerMetricsAsync(CancellationToken cancellationToken = default)
    {
        var samples = await QueryAsync(ContainerQuery, cancellationToken);
        if (samples is null)
        {
            return Unavailable;
        }

        IReadOnlyList<ContainerMetrics> containers = samples
            .Where(sample => sample.Label("name") is not null)
            .GroupBy(sample => sample.Label("name")!, StringComparer.Ordinal)
            .Select(group =>
            {
                var values = ByMetric(group);
                var lastSeen = MetricNormalizer.ToDuration(values.GetValueOrDefault("container:last_seen_age:seconds"));
                var labels = group.First();
                return new ContainerMetrics(
                    Name: group.Key,
                    Image: labels.Label("image"),
                    ComposeProject: labels.Label("compose_project"),
                    ComposeService: labels.Label("compose_service"),
                    IsRunning: values.GetValueOrDefault("container:running:bool") == 1,
                    Health: MetricNormalizer.ToHealth(values.GetValueOrDefault("container:health_state:value")),
                    CpuCores: MetricNormalizer.ToCores(values.GetValueOrDefault("container:cpu_usage:cores")),
                    MemoryWorkingSetBytes: MetricNormalizer.ToBytes(values.GetValueOrDefault("container:memory_working_set:bytes")),
                    MemoryLimitBytes: MetricNormalizer.ToBytes(values.GetValueOrDefault("container:memory_limit:bytes")),
                    Uptime: MetricNormalizer.ToDuration(values.GetValueOrDefault("container:uptime:seconds")),
                    LastSeenAgo: lastSeen ?? TimeSpan.Zero,
                    CollectedAtUtc: group.Max(sample => sample.Timestamp));
            })
            .OrderBy(container => container.Name, StringComparer.Ordinal)
            .ToList();

        return Result<IReadOnlyList<ContainerMetrics>>.Success(containers);
    }

    /// <summary>
    /// Values by metric name. While a container is being recreated, the old and new instance
    /// briefly share a name; the series with the larger value wins, which keeps the running
    /// flag at 1 and the freshest counters.
    /// </summary>
    private static Dictionary<string, double?> ByMetric(IEnumerable<PrometheusSample> samples) =>
        samples
            .GroupBy(sample => sample.MetricName, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Max(sample => sample.Value), StringComparer.Ordinal);

    /// <returns>The samples, or null when Prometheus is unavailable. The cause is logged, not returned:
    /// callers may be public, and internal addresses and error details must not leak.</returns>
    private async Task<IReadOnlyList<PrometheusSample>?> QueryAsync(string promQl, CancellationToken cancellationToken)
    {
        try
        {
            return await prometheus.QueryAsync(promQl, cancellationToken);
        }
        catch (Exception exception) when (IsUnavailable(exception) && !cancellationToken.IsCancellationRequested)
        {
            // A 4xx means our query or configuration is wrong: a bug, so make it loud. Anything else
            // (connection refused, timeout, open circuit, 5xx) is an expected outage. The poller
            // logs the transition once, so logging each failed query here would only add noise.
            if (exception is PrometheusQueryException { StatusCode: >= HttpStatusCode.BadRequest and < HttpStatusCode.InternalServerError })
            {
                LogPrometheusRejectedQuery(exception, promQl);
            }
            else
            {
                LogPrometheusUnavailable(exception, exception.GetType().Name);
            }

            return null;
        }
    }

    // Connection errors, a Prometheus error response, a timeout or an open circuit breaker.
    // Programming errors (ArgumentException, NullReferenceException...) still propagate.
    private static bool IsUnavailable(Exception exception) =>
        exception is HttpRequestException
            or PrometheusQueryException
            or JsonException
            or ExecutionRejectedException
            or TaskCanceledException;

    [LoggerMessage(Level = LogLevel.Debug, Message = "Prometheus is unavailable ({Reason}); returning no metrics")]
    private partial void LogPrometheusUnavailable(Exception exception, string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "Prometheus rejected the query {Query}; check the recording rules and query")]
    private partial void LogPrometheusRejectedQuery(Exception exception, string query);
}
