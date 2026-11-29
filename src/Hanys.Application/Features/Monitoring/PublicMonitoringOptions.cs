namespace Hanys.Application.Features.Monitoring;

/// <summary>What the public live dashboard may show.</summary>
public sealed class PublicMonitoringOptions
{
    public const string SectionName = "Monitoring:Public";

    /// <summary>
    /// Containers shown publicly, by container name (case-insensitive). Everything else on the
    /// server stays private, because a container's name says what software runs there. Empty
    /// means no containers are shown.
    /// </summary>
    public List<string> Containers { get; set; } = [];

    /// <summary>How often the status is re-checked between polls, so a stale or recovered state
    /// reaches clients without waiting for the next poll.</summary>
    public TimeSpan StatusCheckInterval { get; set; } = TimeSpan.FromSeconds(5);

    public IEnumerable<string> Validate()
    {
        if (StatusCheckInterval < TimeSpan.FromSeconds(1))
        {
            yield return $"{SectionName}:{nameof(StatusCheckInterval)} must be at least 1 second.";
        }

        if (Containers.Any(string.IsNullOrWhiteSpace))
        {
            yield return $"{SectionName}:{nameof(Containers)} must not contain empty names.";
        }
    }
}
