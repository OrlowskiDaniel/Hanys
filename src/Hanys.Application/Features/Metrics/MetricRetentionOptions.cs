namespace Hanys.Application.Features.Metrics;

public sealed class MetricRetentionOptions
{
    public const string SectionName = "MetricRetention";

    public bool Enabled { get; set; } = true;

    /// <summary>How long raw metric snapshots are kept.</summary>
    public TimeSpan RawRetention { get; set; } = TimeSpan.FromDays(30);

    /// <summary>How often expired metrics are purged.</summary>
    public TimeSpan PurgeInterval { get; set; } = TimeSpan.FromHours(6);

    /// <summary>Rows deleted per statement, so a large purge never holds long locks.</summary>
    public int BatchSize { get; set; } = 5_000;

    public IEnumerable<string> Validate()
    {
        if (RawRetention < TimeSpan.FromHours(1))
        {
            yield return $"{SectionName}:{nameof(RawRetention)} must be at least one hour.";
        }

        if (PurgeInterval < TimeSpan.FromMinutes(1))
        {
            yield return $"{SectionName}:{nameof(PurgeInterval)} must be at least one minute.";
        }

        if (BatchSize is < 1 or > 100_000)
        {
            yield return $"{SectionName}:{nameof(BatchSize)} must be between 1 and 100000.";
        }
    }
}
