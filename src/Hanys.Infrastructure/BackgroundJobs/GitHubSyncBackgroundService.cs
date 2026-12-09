using Hanys.Application.Features.GitHubSync;
using Hanys.Infrastructure.GitHub;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hanys.Infrastructure.BackgroundJobs;

/// <summary>
/// Runs <see cref="GitHubSynchronizer"/> shortly after start-up and then on a schedule
/// (<see cref="GitHubSyncSchedule"/>). This class only loops and schedules, and makes sure
/// nothing but shutdown stops the loop.
/// </summary>
internal sealed partial class GitHubSyncBackgroundService(
    IServiceScopeFactory scopeFactory,
    GitHubSyncState state,
    IOptions<GitHubSyncOptions> options,
    IOptions<GitHubOptions> gitHubOptions,
    TimeProvider timeProvider,
    ILogger<GitHubSyncBackgroundService> logger) : BackgroundService
{
    /// <summary>Quick follow-ups for statistics GitHub is still computing, before falling back
    /// to the normal interval. Stops a repository GitHub never finishes from causing a run a minute.</summary>
    internal const int MaxPendingFollowUps = 3;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            LogDisabled();
            return;
        }

        if (!gitHubOptions.Value.IsConfigured)
        {
            LogNotConfigured();
            return;
        }

        LogStarted(settings.Interval, gitHubOptions.Value.HasToken);
        state.MarkSchedulerActive(true);
        try
        {
            await RunLoopAsync(settings, stoppingToken);
        }
        finally
        {
            state.MarkSchedulerActive(false);
        }

        LogStopped();
    }

    private async Task RunLoopAsync(GitHubSyncOptions settings, CancellationToken stoppingToken)
    {
        if (!await DelayAsync(settings.StartupDelay, stoppingToken))
        {
            return;
        }

        var pendingFollowUps = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            GitHubSyncResult? result = null;
            state.ConsumeRunRequest();
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                result = await scope.ServiceProvider.GetRequiredService<GitHubSynchronizer>().SyncAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break; // Shutting down mid-run: not an error. The next start picks up from the database.
            }
            catch (Exception exception)
            {
                // A bug, or the database is down. The synchronizer already marked the state.
                LogRunCrashed(exception);
            }

            var delay = GitHubSyncSchedule.NextDelay(result, state.ConsecutiveFailures, settings, timeProvider.GetUtcNow());
            if (result is { PendingStatistics: > 0 } && delay < settings.Interval && !result.RateLimited && state.ConsecutiveFailures == 0)
            {
                pendingFollowUps++;
                if (pendingFollowUps > MaxPendingFollowUps)
                {
                    delay = settings.Interval;
                    pendingFollowUps = 0;
                }
            }
            else
            {
                pendingFollowUps = 0;
            }

            state.ScheduleNext(timeProvider.GetUtcNow() + delay);
            LogNextRun(delay);

            if (!await DelayAsync(delay, stoppingToken))
            {
                break;
            }
        }
    }

    /// <summary>Waits for the delay or a manual run request (admin "Sync now"), whichever comes first.</summary>
    /// <returns>False when shutting down.</returns>
    private async Task<bool> DelayAsync(TimeSpan delay, CancellationToken stoppingToken)
    {
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var delayTask = Task.Delay(delay, timeProvider, wait.Token);
        await Task.WhenAny(delayTask, state.RunRequested);
        await wait.CancelAsync();
        return !stoppingToken.IsCancellationRequested;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "GitHub sync disabled (GitHub:Sync:Enabled is false)")]
    private partial void LogDisabled();

    [LoggerMessage(Level = LogLevel.Information, Message = "GitHub sync not started: GitHub:Username is not set")]
    private partial void LogNotConfigured();

    [LoggerMessage(Level = LogLevel.Information, Message = "GitHub sync started, every {Interval} (token configured: {HasToken})")]
    private partial void LogStarted(TimeSpan interval, bool hasToken);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Next GitHub sync in {Delay}")]
    private partial void LogNextRun(TimeSpan delay);

    [LoggerMessage(Level = LogLevel.Information, Message = "GitHub sync stopped")]
    private partial void LogStopped();

    [LoggerMessage(Level = LogLevel.Error, Message = "A GitHub sync run failed unexpectedly; syncing continues")]
    private partial void LogRunCrashed(Exception exception);
}
