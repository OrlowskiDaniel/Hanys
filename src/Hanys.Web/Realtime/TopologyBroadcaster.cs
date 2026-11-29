using System.Text.Json;
using Hanys.Application.Features.Monitoring;
using Hanys.Application.Features.ServiceHealth;
using Hanys.Application.Features.Topology;
using Hanys.Application.Interfaces.Persistence;
using Hanys.Contracts.Responses;

namespace Hanys.Web.Realtime;

/// <summary>
/// Keeps topology viewers current:
/// <list type="bullet">
/// <item>Reads the node structure from the database at start-up and every minute (names, parents
/// and visibility change rarely).</item>
/// <item>Wakes the moment a health check or metrics poll finishes, and publishes the new topology,
/// but only when something visible changed. A check with the same result isn't pushed.</item>
/// </list>
/// </summary>
internal sealed partial class TopologyBroadcaster(
    TopologyState topology,
    ServiceHealthTracker checks,
    MonitoringState monitoring,
    TopologyUpdates updates,
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    ILogger<TopologyBroadcaster> logger) : BackgroundService
{
    internal static readonly TimeSpan StructureRefreshInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan IdleCheck = TimeSpan.FromSeconds(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var lastStructureRefresh = DateTimeOffset.MinValue;
        var (checksSeen, monitoringSeen) = (checks.Version, monitoring.Version);
        string? published = null;

        while (!stoppingToken.IsCancellationRequested)
        {
            if (timeProvider.GetUtcNow() - lastStructureRefresh >= StructureRefreshInterval
                && await RefreshStructureAsync(stoppingToken))
            {
                lastStructureRefresh = timeProvider.GetUtcNow();
            }

            var current = topology.GetCurrent();
            var fingerprint = Fingerprint(current);
            if (fingerprint != published)
            {
                published = fingerprint;
                await updates.PublishAsync(current);
            }

            try
            {
                // Whichever changes first: a health check or a metrics poll. The timeout makes the
                // loop come round for the structure refresh even when nothing is happening.
                using var any = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                var checkChange = checks.WaitForChangeAsync(checksSeen, IdleCheck, any.Token);
                var monitoringChange = monitoring.WaitForChangeAsync(monitoringSeen, IdleCheck, any.Token);
                await Task.WhenAny(checkChange, monitoringChange);
                await any.CancelAsync();
                (checksSeen, monitoringSeen) = (checks.Version, monitoring.Version);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private async Task<bool> RefreshStructureAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            await topology.RefreshStructureAsync(scope.ServiceProvider.GetRequiredService<IServiceNodeRepository>(), stoppingToken);
            return true;
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
        {
            // Database down: keep showing the last known structure with live status, retry next round.
            LogRefreshFailed(exception);
            return false;
        }
    }

    // Everything a viewer can see, minus the timestamp of this build: identical topologies aren't re-sent.
    private static string Fingerprint(TopologyResponse topology) =>
        JsonSerializer.Serialize(topology with { GeneratedAtUtc = default });

    [LoggerMessage(Level = LogLevel.Warning, Message = "Refreshing the topology structure failed; retrying shortly")]
    private partial void LogRefreshFailed(Exception exception);
}
