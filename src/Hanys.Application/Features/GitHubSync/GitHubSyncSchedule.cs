namespace Hanys.Application.Features.GitHubSync;

/// <summary>When to synchronize next.</summary>
public static class GitHubSyncSchedule
{
    /// <summary>A small margin after a rate-limit reset, in case GitHub's clock is ahead of ours.</summary>
    internal static readonly TimeSpan ResetMargin = TimeSpan.FromSeconds(5);

    /// <param name="result">The last run; null when it crashed.</param>
    /// <param name="consecutiveFailures">Including the last run.</param>
    public static TimeSpan NextDelay(
        GitHubSyncResult? result, int consecutiveFailures, GitHubSyncOptions options, DateTimeOffset nowUtc)
    {
        // Rate limited: come back when the window resets, to finish what was skipped. Never
        // sooner than RetryDelay, never later than the normal interval.
        if (result is { RateLimited: true })
        {
            return result.RetryAtUtc is { } retryAt
                ? Clamp(retryAt - nowUtc + ResetMargin, options.RetryDelay, options.Interval)
                : options.Interval;
        }

        // Failed or crashed: back off 1, 2, 4... x RetryDelay, up to the interval.
        if (consecutiveFailures > 0)
        {
            var factor = Math.Pow(2, Math.Min(consecutiveFailures - 1, 30));
            return Clamp(TimeSpan.FromTicks((long)Math.Min(options.RetryDelay.Ticks * factor, options.Interval.Ticks)),
                options.RetryDelay, options.Interval);
        }

        // GitHub was still computing some activity statistics; they're usually ready within a minute.
        if (result is { PendingStatistics: > 0 })
        {
            return options.RetryDelay;
        }

        return options.Interval;
    }

    private static TimeSpan Clamp(TimeSpan value, TimeSpan min, TimeSpan max) =>
        value < min ? min : value > max ? max : value;
}
