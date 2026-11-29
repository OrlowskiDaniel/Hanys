using System.Text.RegularExpressions;
using Hanys.Application.Interfaces.Monitoring;
using Hanys.Application.Interfaces.Persistence;
using Hanys.Domain.Entities;
using Hanys.Domain.ValueObjects;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hanys.Application.Features.Monitoring;

/// <summary>
/// One poll: read metrics, publish them to <see cref="MonitoringState"/>, and periodically store
/// host metrics for history. Scoped (one instance per poll), because persistence uses the
/// scoped repositories and DbContext.
/// </summary>
public sealed partial class MonitoringPoller(
    IMonitoringService monitoring,
    MonitoringState state,
    IServiceNodeRepository nodes,
    IServerMetricRepository metrics,
    IUnitOfWork unitOfWork,
    IOptions<MonitoringPollingOptions> options,
    TimeProvider timeProvider,
    ILogger<MonitoringPoller> logger)
{
    /// <returns>True when fresh metrics were published.</returns>
    /// <exception cref="OperationCanceledException">The poll was cancelled (shutdown).</exception>
    public async Task<bool> PollAsync(CancellationToken cancellationToken)
    {
        var hosts = await monitoring.GetHostMetricsAsync(cancellationToken);
        var containers = await monitoring.GetContainerMetricsAsync(cancellationToken);

        // Both come from the same Prometheus, so treat either failing as the poll failing, and
        // keep the previous complete snapshot rather than publishing half of one.
        if (!hosts.IsSuccess || !containers.IsSuccess)
        {
            var code = (hosts.Error ?? containers.Error)!.Code;
            var failures = state.RecordFailure(code);
            // Log the transition, not every failed poll: an outage overnight would otherwise
            // write thousands of identical warnings.
            if (failures == 1)
            {
                LogBecameUnavailable(code);
            }
            else
            {
                LogStillUnavailable(failures, code);
            }

            return false;
        }

        var previousFailures = state.ConsecutiveFailures;
        state.RecordSuccess(new MonitoringSnapshot(hosts.Value, containers.Value, timeProvider.GetUtcNow()));
        if (previousFailures > 0)
        {
            LogRecovered(previousFailures);
        }

        if (options.Value.PersistMetrics && state.IsPersistDue())
        {
            await PersistAsync(hosts.Value, cancellationToken);
        }

        return true;
    }

    /// <summary>
    /// Stores one row per host. A failure here (e.g. the database is down) is logged and
    /// flagged, but never breaks live monitoring.
    /// </summary>
    private async Task PersistAsync(IReadOnlyList<HostMetrics> hosts, CancellationToken cancellationToken)
    {
        try
        {
            var stored = 0;
            foreach (var host in hosts)
            {
                // History needs a complete snapshot. CPU, for example, is missing for about a
                // minute after Prometheus starts.
                if (host is not { CpuUsage: { } cpu, Memory: { } memory, Disk: { } disk, Uptime: { } uptime })
                {
                    LogSkippedIncomplete(host.Host);
                    continue;
                }

                if (await FindOrRegisterHostAsync(host.Host, cancellationToken) is not { } nodeId)
                {
                    continue;
                }

                metrics.Add(ServerMetric.Record(nodeId, host.CollectedAtUtc, cpu, memory, disk, uptime));
                stored++;
            }

            await unitOfWork.SaveChangesAsync(cancellationToken);
            state.RecordPersistResult(succeeded: true);
            LogPersisted(stored);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            state.RecordPersistResult(succeeded: false);
            LogPersistFailed(exception);
        }
    }

    /// <summary>
    /// Hosts are registered as service nodes the first time they report, keyed by a slug of
    /// their name (e.g. "docker-host"). Phase 6 adds managed node definitions; this keeps
    /// history working until then.
    /// </summary>
    private async Task<Guid?> FindOrRegisterHostAsync(string hostName, CancellationToken cancellationToken)
    {
        if (!Slug.TryCreate(ToSlugText(hostName), out var slug))
        {
            LogUnusableHostName(hostName);
            return null;
        }

        if (await nodes.FindIdBySlugAsync(slug, cancellationToken) is { } existing)
        {
            return existing;
        }

        var node = ServiceNode.Create(hostName, slug, "Registered automatically by monitoring.", timeProvider.GetUtcNow());
        nodes.Add(node);
        LogRegisteredHost(hostName, slug.Value);
        return node.Id;
    }

    /// <summary>"Docker Host_01" becomes "docker-host-01".</summary>
    internal static string ToSlugText(string name) =>
        NonSlugCharacters().Replace(name.Trim().ToLowerInvariant(), "-").Trim('-');

    [GeneratedRegex("[^a-z0-9]+", RegexOptions.CultureInvariant)]
    private static partial Regex NonSlugCharacters();

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Monitoring data is unavailable ({ErrorCode}); keeping the last snapshot and retrying with back-off")]
    private partial void LogBecameUnavailable(string errorCode);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Monitoring still unavailable after {Failures} polls ({ErrorCode})")]
    private partial void LogStillUnavailable(int failures, string errorCode);

    [LoggerMessage(Level = LogLevel.Information, Message = "Monitoring recovered after {Failures} failed polls")]
    private partial void LogRecovered(int failures);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Stored {Count} host metric snapshot(s)")]
    private partial void LogPersisted(int count);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Skipped storing metrics for {Host}: snapshot is incomplete")]
    private partial void LogSkippedIncomplete(string host);

    [LoggerMessage(Level = LogLevel.Information, Message = "Registered monitored host {Host} as service node '{Slug}'")]
    private partial void LogRegisteredHost(string host, string slug);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Cannot store metrics for host {Host}: its name doesn't form a valid slug")]
    private partial void LogUnusableHostName(string host);

    [LoggerMessage(Level = LogLevel.Error, Message = "Storing host metrics failed; live monitoring continues")]
    private partial void LogPersistFailed(Exception exception);
}
