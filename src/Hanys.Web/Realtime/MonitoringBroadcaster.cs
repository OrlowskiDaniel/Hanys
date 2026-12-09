using Hanys.Application.Features.Monitoring;
using Hanys.Contracts.Realtime;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;

namespace Hanys.Web.Realtime;

/// <summary>
/// Pushes monitoring updates to every connected client.
/// <list type="bullet">
/// <item><b>Event-driven:</b> it wakes the moment a poll finishes, so clients get new data as
/// fast as Prometheus delivers it. With the default settings that's every 15 s.</item>
/// <item><b>Status checks:</b> between polls it re-checks the status every
/// <see cref="PublicMonitoringOptions.StatusCheckInterval"/>, so "data is stale" reaches
/// clients even if no poll finishes (for example, a poll stuck on a slow Prometheus).</item>
/// <item><b>Quiet:</b> it sends only when there's new data or the status changed.</item>
/// <item><b>Two audiences:</b> hub clients over SignalR, and Blazor components in-process
/// through <see cref="LiveMonitoringUpdates"/>.</item>
/// </list>
/// </summary>
internal sealed partial class MonitoringBroadcaster(
    MonitoringState state,
    IPublicMonitoringFeed feed,
    IHubContext<MonitoringHub, IMonitoringClient> hub,
    MonitoringConnections connections,
    LiveMonitoringUpdates components,
    IOptions<PublicMonitoringOptions> options,
    ILogger<MonitoringBroadcaster> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = options.Value.StatusCheckInterval;
        var seenVersion = state.Version;
        // Start from the current status, not "unknown": a client connecting before the first
        // check has already received this status from the hub.
        var knownStatus = feed.GetCurrent().Status;

        while (!stoppingToken.IsCancellationRequested)
        {
            bool newData;
            try
            {
                newData = await state.WaitForChangeAsync(seenVersion, interval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }

            seenVersion = state.Version;

            // Track the status even when nobody is listening. A client that connects gets the
            // current state from the hub straight away, so it needs a push only when something
            // changes after that, not a repeat of what it just received.
            var update = feed.GetCurrent();
            var changed = newData || update.Status != knownStatus;
            knownStatus = update.Status;
            if (!changed)
            {
                continue;
            }

            try
            {
                // Same update, same moment, for both audiences: Blazor components in-process,
                // and SignalR clients of the hub (if any are connected).
                await components.PublishAsync(update);
                if (connections.Count > 0)
                {
                    // Clients.All only targets live connections; dropped clients are skipped by SignalR.
                    await hub.Clients.All.MonitoringUpdated(update);
                }

                LogBroadcast(update.Status, connections.Count + components.SubscriberCount);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // Keep broadcasting: one failed send must not end live updates for everyone.
                LogBroadcastFailed(exception);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Broadcast monitoring update ({Status}) to {Count} client(s)")]
    private partial void LogBroadcast(string status, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Broadcasting a monitoring update failed; retrying on the next change")]
    private partial void LogBroadcastFailed(Exception exception);
}
