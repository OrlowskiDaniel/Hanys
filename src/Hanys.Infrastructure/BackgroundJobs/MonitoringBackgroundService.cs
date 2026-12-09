using Hanys.Application.Features.Monitoring;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hanys.Infrastructure.BackgroundJobs;

/// <summary>
/// Polls Prometheus on a schedule and keeps <see cref="MonitoringState"/> current. The work of
/// one poll lives in <see cref="MonitoringPoller"/>; this class only loops, schedules and makes
/// sure nothing can stop the loop except shutdown.
/// </summary>
internal sealed partial class MonitoringBackgroundService(
    IServiceScopeFactory scopeFactory,
    MonitoringState state,
    IOptions<MonitoringPollingOptions> options,
    TimeProvider timeProvider,
    ILogger<MonitoringBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            LogDisabled();
            return;
        }

        LogStarted(settings.Interval);

        // Poll immediately at start-up, so dashboards have data without waiting a full interval.
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<MonitoringPoller>().PollAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break; // Shutting down mid-poll: not an error.
            }
            catch (Exception exception)
            {
                // A bug or an unexpected dependency failure. Record it and keep polling: one bad
                // poll must not stop monitoring for the rest of the app's lifetime.
                state.RecordFailure("monitoring.poll_failed");
                LogPollCrashed(exception);
            }

            var delay = PollSchedule.NextDelay(state.ConsecutiveFailures, settings);
            try
            {
                await Task.Delay(delay, timeProvider, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        LogStopped();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Monitoring polling disabled (Monitoring:Polling:Enabled is false)")]
    private partial void LogDisabled();

    [LoggerMessage(Level = LogLevel.Information, Message = "Monitoring polling started, every {Interval}")]
    private partial void LogStarted(TimeSpan interval);

    [LoggerMessage(Level = LogLevel.Information, Message = "Monitoring polling stopped")]
    private partial void LogStopped();

    [LoggerMessage(Level = LogLevel.Error, Message = "A monitoring poll failed unexpectedly; polling continues")]
    private partial void LogPollCrashed(Exception exception);
}
