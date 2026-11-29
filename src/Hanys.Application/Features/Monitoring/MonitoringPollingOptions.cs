namespace Hanys.Application.Features.Monitoring;

public sealed class MonitoringPollingOptions
{
    public const string SectionName = "Monitoring:Polling";

    public bool Enabled { get; set; } = true;

    /// <summary>How often metrics are read from Prometheus. Matches its 15s scrape interval:
    /// polling faster only returns the same values again.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>While Prometheus is unavailable the interval doubles after each failure, up to this.</summary>
    public TimeSpan MaxBackoff { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>
    /// How long the last good snapshot counts as current. After this with no successful poll,
    /// monitoring reports Unavailable instead of Degraded.
    /// </summary>
    public TimeSpan StaleAfter { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// The oldest snapshot readers are still given as a fallback while Prometheus is down,
    /// marked stale. Older than this, readers get "unavailable" instead: a container list from
    /// an hour ago is more misleading than no list.
    /// </summary>
    public TimeSpan MaxFallbackAge { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>Store host metrics in PostgreSQL for history (the server_metrics table).</summary>
    public bool PersistMetrics { get; set; } = true;

    /// <summary>
    /// How often a host snapshot is stored. Prometheus keeps the fine-grained data; one point a
    /// minute is plenty for history charts (1,440 rows per host per day).
    /// </summary>
    public TimeSpan PersistInterval { get; set; } = TimeSpan.FromMinutes(1);

    public IEnumerable<string> Validate()
    {
        if (Interval < TimeSpan.FromSeconds(1))
        {
            yield return $"{SectionName}:{nameof(Interval)} must be at least 1 second.";
        }

        if (MaxBackoff < Interval)
        {
            yield return $"{SectionName}:{nameof(MaxBackoff)} must be at least {nameof(Interval)}.";
        }

        if (StaleAfter < Interval)
        {
            yield return $"{SectionName}:{nameof(StaleAfter)} must be at least {nameof(Interval)}.";
        }

        if (MaxFallbackAge < StaleAfter)
        {
            yield return $"{SectionName}:{nameof(MaxFallbackAge)} must be at least {nameof(StaleAfter)}.";
        }

        if (PersistInterval < Interval)
        {
            yield return $"{SectionName}:{nameof(PersistInterval)} must be at least {nameof(Interval)}.";
        }
    }
}
