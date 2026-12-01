using Hanys.Domain.Common;
using Hanys.Domain.Enums;

namespace Hanys.Domain.Entities;

/// <summary>One GitHub synchronization run, kept as history for status pages and troubleshooting.</summary>
public sealed class RepositorySyncRun
{
    public const int ErrorCodeMaxLength = 64;

    private RepositorySyncRun()
    {
        // Required by EF Core.
    }

    public long Id { get; private set; }

    public DateTimeOffset StartedAtUtc { get; private set; }

    public DateTimeOffset FinishedAtUtc { get; private set; }

    public RepositorySyncOutcome Outcome { get; private set; }

    public int Added { get; private set; }

    public int Updated { get; private set; }

    public int Unchanged { get; private set; }

    public int Removed { get; private set; }

    /// <summary>Repositories whose languages, commits and activity were refreshed.</summary>
    public int DetailsRefreshed { get; private set; }

    /// <summary>Why the run failed or was partial, as a fixed code such as <c>github.rate_limited</c>.
    /// Never GitHub's raw error text.</summary>
    public string? ErrorCode { get; private set; }

    /// <summary>REST requests left in GitHub's rate-limit window after the run.</summary>
    public int? RateLimitRemaining { get; private set; }

    public TimeSpan Duration => FinishedAtUtc - StartedAtUtc;

    public static RepositorySyncRun Record(
        DateTimeOffset startedAtUtc,
        DateTimeOffset finishedAtUtc,
        RepositorySyncOutcome outcome,
        RepositorySyncCounts counts,
        string? errorCode,
        int? rateLimitRemaining)
    {
        var started = Guard.Utc(startedAtUtc, nameof(startedAtUtc));
        var finished = Guard.Utc(finishedAtUtc, nameof(finishedAtUtc));
        if (finished < started)
        {
            throw new DomainValidationException("A sync run cannot finish before it started.");
        }

        if (outcome == RepositorySyncOutcome.Succeeded && errorCode is not null)
        {
            throw new DomainValidationException("A successful sync run has no error code.");
        }

        if (outcome != RepositorySyncOutcome.Succeeded && string.IsNullOrWhiteSpace(errorCode))
        {
            throw new DomainValidationException("A failed or partial sync run needs an error code.");
        }

        ArgumentNullException.ThrowIfNull(counts);
        return new RepositorySyncRun
        {
            StartedAtUtc = started,
            FinishedAtUtc = finished,
            Outcome = outcome,
            Added = counts.Added,
            Updated = counts.Updated,
            Unchanged = counts.Unchanged,
            Removed = counts.Removed,
            DetailsRefreshed = counts.DetailsRefreshed,
            ErrorCode = Guard.OptionalText(errorCode, ErrorCodeMaxLength, "Error code"),
            RateLimitRemaining = rateLimitRemaining
        };
    }
}

public sealed record RepositorySyncCounts(int Added, int Updated, int Unchanged, int Removed, int DetailsRefreshed)
{
    public static readonly RepositorySyncCounts None = new(0, 0, 0, 0, 0);
}
