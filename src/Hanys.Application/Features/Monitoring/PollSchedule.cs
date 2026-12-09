namespace Hanys.Application.Features.Monitoring;

/// <summary>When to poll next.</summary>
public static class PollSchedule
{
    /// <summary>
    /// The normal interval while healthy. After failures it doubles each time (15s, 30s, 60s...)
    /// up to MaxBackoff, so a Prometheus that is down isn't polled every 15 seconds for hours,
    /// and the logs stay quiet. It returns to the normal interval on the first success.
    /// </summary>
    public static TimeSpan NextDelay(int consecutiveFailures, MonitoringPollingOptions options)
    {
        if (consecutiveFailures <= 0)
        {
            return options.Interval;
        }

        // Cap the exponent so the multiplication can't overflow for very long outages.
        var factor = Math.Pow(2, Math.Min(consecutiveFailures, 30));
        var delay = TimeSpan.FromTicks((long)Math.Min(options.Interval.Ticks * factor, options.MaxBackoff.Ticks));
        return delay < options.Interval ? options.Interval : delay;
    }
}
