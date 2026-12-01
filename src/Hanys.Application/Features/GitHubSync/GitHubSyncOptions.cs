namespace Hanys.Application.Features.GitHubSync;

public sealed class GitHubSyncOptions
{
    public const string SectionName = "GitHub:Sync";

    /// <summary>Turns the scheduled synchronization off. It also does nothing while
    /// <c>GitHub:Username</c> is empty.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Time between runs. A run costs about 3 requests per repository whose details are stale,
    /// plus 2. Unchanged data costs nothing with a token (ETags), so hourly is cheap; without a
    /// token (60 requests an hour) keep it at several hours.
    /// </summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromHours(1);

    /// <summary>Wait after start-up before the first run, so it doesn't compete with migrations
    /// and the first monitoring polls.</summary>
    public TimeSpan StartupDelay { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// First wait after a failed run. It doubles with each further failure, up to
    /// <see cref="Interval"/>. Also the shortest wait for a rate-limit reset.
    /// </summary>
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Languages, commits and activity are refreshed after each push, and at least this often
    /// otherwise: the weekly activity window moves even when nothing is pushed.
    /// </summary>
    public TimeSpan DetailsMaxAge { get; set; } = TimeSpan.FromDays(1);

    /// <summary>Recent commits stored per repository.</summary>
    public int RecentCommitCount { get; set; } = 5;

    /// <summary>Finished runs kept in the sync history.</summary>
    public int RunHistoryLimit { get; set; } = 200;

    /// <summary>
    /// How long the repository list is cached in memory. Every sync clears the cache as well,
    /// so this only bounds staleness if the database is changed by something else.
    /// </summary>
    public TimeSpan CacheDuration { get; set; } = TimeSpan.FromMinutes(30);

    public IEnumerable<string> Validate()
    {
        if (Interval < TimeSpan.FromMinutes(5))
        {
            yield return $"{SectionName}:{nameof(Interval)} must be at least 5 minutes.";
        }

        if (StartupDelay < TimeSpan.Zero)
        {
            yield return $"{SectionName}:{nameof(StartupDelay)} cannot be negative.";
        }

        if (RetryDelay < TimeSpan.FromSeconds(10) || RetryDelay > Interval)
        {
            yield return $"{SectionName}:{nameof(RetryDelay)} must be between 10 seconds and {nameof(Interval)}.";
        }

        if (DetailsMaxAge < Interval)
        {
            yield return $"{SectionName}:{nameof(DetailsMaxAge)} must be at least {nameof(Interval)}.";
        }

        if (RecentCommitCount is < 1 or > 20)
        {
            yield return $"{SectionName}:{nameof(RecentCommitCount)} must be between 1 and 20.";
        }

        if (RunHistoryLimit is < 1 or > 10_000)
        {
            yield return $"{SectionName}:{nameof(RunHistoryLimit)} must be between 1 and 10000.";
        }

        if (CacheDuration < TimeSpan.FromSeconds(1))
        {
            yield return $"{SectionName}:{nameof(CacheDuration)} must be at least 1 second.";
        }
    }
}
