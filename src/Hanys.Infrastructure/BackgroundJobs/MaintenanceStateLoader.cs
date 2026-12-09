using Hanys.Application.Features.Maintenance;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Hanys.Infrastructure.BackgroundJobs;

/// <summary>
/// Reads the stored maintenance setting into <see cref="MaintenanceState"/> at startup, retrying
/// until the database answers. Requests never wait for it: until it's loaded the site is open,
/// which is the right side to fail on.
/// </summary>
internal sealed partial class MaintenanceStateLoader(
    IServiceScopeFactory scopeFactory,
    MaintenanceState state,
    TimeProvider timeProvider,
    ILogger<MaintenanceStateLoader> logger) : BackgroundService
{
    internal static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested && !state.IsLoaded)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var status = await scope.ServiceProvider.GetRequiredService<MaintenanceService>().LoadAsync(stoppingToken);
                if (status.IsEnabled)
                {
                    LogStartedInMaintenance();
                }

                return;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                LogLoadFailed(exception);
            }

            try
            {
                await Task.Delay(RetryDelay, timeProvider, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Starting with maintenance mode on: visitors see the maintenance page until an admin turns it off")]
    private partial void LogStartedInMaintenance();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not read the maintenance setting; the site stays open and it's retried in 30 seconds")]
    private partial void LogLoadFailed(Exception exception);
}
