using Hanys.Application.Features.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hanys.Infrastructure.BackgroundJobs;

/// <summary>Runs <see cref="MetricRetentionService"/> on startup and then every purge interval.</summary>
internal sealed class MetricRetentionBackgroundService(
    IServiceScopeFactory scopeFactory,
    IOptions<MetricRetentionOptions> options,
    TimeProvider timeProvider,
    ILogger<MetricRetentionBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            logger.LogInformation("Metric retention is disabled");
            return;
        }

        using var timer = new PeriodicTimer(settings.PurgeInterval, timeProvider);
        do
        {
            await PurgeAsync(stoppingToken);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task PurgeAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var retention = scope.ServiceProvider.GetRequiredService<MetricRetentionService>();

            var deleted = await retention.PurgeExpiredAsync(stoppingToken);
            logger.LogInformation("Metric retention purge deleted {DeletedCount} expired metric(s)", deleted);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
        catch (Exception exception)
        {
            // Keep the worker alive; the next tick retries.
            logger.LogError(exception, "Metric retention purge failed");
        }
    }
}
