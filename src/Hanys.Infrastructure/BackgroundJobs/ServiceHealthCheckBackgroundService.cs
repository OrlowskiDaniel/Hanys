using Hanys.Application.Features.ServiceHealth;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hanys.Infrastructure.BackgroundJobs;

/// <summary>
/// Runs every monitored service's checks, each in its own loop with its own interval. So a
/// service that hangs, crashes or is slow can never delay, skip or break another service's checks.
/// Also keeps service_nodes in sync with the configured definitions.
/// </summary>
internal sealed partial class ServiceHealthCheckBackgroundService(
    IServiceScopeFactory scopeFactory,
    IOptions<ServiceCheckOptions> options,
    TimeProvider timeProvider,
    ILogger<ServiceHealthCheckBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Enabled || settings.Services.Count == 0)
        {
            LogDisabled();
            return;
        }

        LogStarted(settings.Services.Count);

        // Sync once before the first checks, so their results have a node to be stored on.
        // (Whatever happens, checks start: a sync failure only delays storing, not checking.)
        var resolved = await SyncOnceAsync(stoppingToken);

        var loops = settings.Services
            .Select((service, index) => CheckLoopAsync(service, index, settings.Services.Count, stoppingToken))
            .Append(SyncLoopAsync(settings.SyncInterval, resolved, stoppingToken));
        await Task.WhenAll(loops);
    }

    /// <summary>
    /// Re-syncs every SyncInterval, but every 30 s while a sync failed or a parent was missing
    /// (the host is registered by the metrics poller shortly after start-up).
    /// </summary>
    private async Task SyncLoopAsync(TimeSpan interval, bool resolved, CancellationToken stoppingToken)
    {
        while (await WaitAsync(resolved ? interval : PendingSyncInterval, stoppingToken))
        {
            resolved = await SyncOnceAsync(stoppingToken);
        }
    }

    private static readonly TimeSpan PendingSyncInterval = TimeSpan.FromSeconds(30);

    /// <returns>True when fully synced; false when it failed or a parent is still missing.</returns>
    private async Task<bool> SyncOnceAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<ServiceDefinitionSync>().SyncAsync(stoppingToken);
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
        {
            // E.g. the database is still starting. Checks run anyway; their results are stored once it's back.
            LogSyncFailed(exception);
            return false;
        }
    }

    private async Task CheckLoopAsync(MonitoredServiceDefinition service, int index, int count, CancellationToken stoppingToken)
    {
        // Spread the first checks over one interval, so services aren't all checked in the same instant.
        if (!await WaitAsync(service.Interval * index / count, stoppingToken))
        {
            return;
        }

        do
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<ServiceHealthChecker>().CheckAsync(service, stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                // A bug in one check must not end that service's monitoring, let alone anyone else's.
                LogCheckCrashed(exception, service.Slug);
            }
        }
        while (await WaitAsync(service.Interval, stoppingToken));
    }

    /// <returns>False when shutting down.</returns>
    private async Task<bool> WaitAsync(TimeSpan delay, CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(delay, timeProvider, stoppingToken);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Service health checks disabled or none configured")]
    private partial void LogDisabled();

    [LoggerMessage(Level = LogLevel.Information, Message = "Checking {Count} monitored service(s)")]
    private partial void LogStarted(int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Syncing service definitions failed; retrying on the next sync")]
    private partial void LogSyncFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Checking service '{Slug}' failed unexpectedly; its checks continue")]
    private partial void LogCheckCrashed(Exception exception, string slug);
}
