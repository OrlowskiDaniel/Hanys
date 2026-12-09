using Hanys.Application.Common;
using Hanys.Application.Interfaces.GitHub;
using Hanys.Application.Interfaces.Persistence;
using Hanys.Domain.Entities;
using Hanys.Domain.Enums;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hanys.Application.Features.GitHubSync;

/// <summary>
/// One synchronization run: mirrors the account's public repositories into the database.
/// </summary>
/// <remarks>
/// <para>Order of work, cheapest and most important first:</para>
/// <list type="number">
/// <item>The repository list (1 request per 100 repositories). If it fails, nothing changes.</item>
/// <item>Pins (1 GraphQL request).</item>
/// <item>Saved. The list is now current even if what follows is cut short.</item>
/// <item>Languages, recent commits and weekly activity (3 requests per repository), only for
/// repositories pushed since their last refresh or older than DetailsMaxAge, most recently
/// pushed first. A rate limit or outage stops this step; the rest is picked up next run.</item>
/// </list>
/// </remarks>
public sealed partial class GitHubSynchronizer(
    IGitHubService github,
    ISourceRepositoryRepository repositories,
    IRepositorySyncRunRepository runs,
    IUnitOfWork unitOfWork,
    HybridCache cache,
    GitHubSyncState state,
    IOptions<GitHubSyncOptions> options,
    TimeProvider timeProvider,
    ILogger<GitHubSynchronizer> logger)
{
    /// <summary>Cache tag for everything derived from synchronized repositories.</summary>
    public const string CacheTag = "github-repositories";

    public async Task<GitHubSyncResult> SyncAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var startedAt = timeProvider.GetUtcNow();
        var startTimestamp = timeProvider.GetTimestamp();
        state.MarkStarted(startedAt);

        GitHubSyncResult result;
        try
        {
            result = await RunAsync(settings, startedAt, cancellationToken);
        }
        catch
        {
            state.MarkCrashed();
            throw;
        }

        if (!result.Skipped)
        {
            await RecordRunAsync(result, settings, cancellationToken);
        }

        state.MarkFinished(result);
        LogResult(result, timeProvider.GetElapsedTime(startTimestamp));
        return result;
    }

    private async Task<GitHubSyncResult> RunAsync(GitHubSyncOptions settings, DateTimeOffset startedAt, CancellationToken cancellationToken)
    {
        var listed = await github.GetPublicRepositoriesAsync(cancellationToken);
        if (!listed.IsSuccess)
        {
            return listed.Error == GitHubErrors.NotConfigured
                ? Finish(null, RepositorySyncCounts.None, null, 0)
                : Finish(RepositorySyncOutcome.Failed, RepositorySyncCounts.None, listed.Error.Code, 0);
        }

        var now = timeProvider.GetUtcNow();
        var stored = (await repositories.ListAllForSyncAsync(cancellationToken)).ToDictionary(repository => repository.GitHubId);
        int added = 0, updated = 0, unchanged = 0, removed = 0;

        foreach (var remote in listed.Value)
        {
            var info = ToInfo(remote);
            if (stored.TryGetValue(remote.Id, out var existing))
            {
                if (existing.Update(info, now))
                {
                    updated++;
                    LogRepositoryUpdated(remote.FullName);
                }
                else
                {
                    unchanged++;
                }
            }
            else
            {
                var created = SourceRepository.Create(remote.Id, info, now);
                repositories.Add(created);
                stored[remote.Id] = created;
                added++;
                LogRepositoryAdded(remote.FullName);
            }
        }

        var listedIds = listed.Value.Select(remote => remote.Id).ToHashSet();
        foreach (var gone in stored.Values.Where(repository => !listedIds.Contains(repository.GitHubId)))
        {
            if (gone.MarkRemoved(now))
            {
                removed++;
                LogRepositoryRemoved(gone.FullName);
            }
        }

        var active = stored.Values.Where(repository => !repository.IsRemoved).ToList();
        var partialCode = await SyncPinsAsync(active, cancellationToken);

        // Commit the list now: the detail requests below can take a while or be cut short.
        await unitOfWork.SaveChangesAsync(cancellationToken);

        var (detailsRefreshed, pending, detailsError) = await RefreshDetailsAsync(active, settings, now, cancellationToken);
        partialCode ??= detailsError;
        await unitOfWork.SaveChangesAsync(cancellationToken);

        var counts = new RepositorySyncCounts(added, updated, unchanged, removed, detailsRefreshed);
        return Finish(partialCode is null ? RepositorySyncOutcome.Succeeded : RepositorySyncOutcome.Partial, counts, partialCode, pending);

        GitHubSyncResult Finish(RepositorySyncOutcome? outcome, RepositorySyncCounts counts, string? errorCode, int pendingStatistics)
        {
            var finishedAt = timeProvider.GetUtcNow();
            DateTimeOffset? retryAt = errorCode == "github.rate_limited" && github.CurrentRateLimit is { } limit && limit.ResetsAtUtc > finishedAt
                ? limit.ResetsAtUtc
                : null;
            return new GitHubSyncResult(outcome, counts, errorCode, pendingStatistics, retryAt, startedAt, finishedAt);
        }
    }

    /// <returns>An error code when pins couldn't be read; existing pins are then kept.</returns>
    private async Task<string?> SyncPinsAsync(IReadOnlyList<SourceRepository> active, CancellationToken cancellationToken)
    {
        var pinned = await github.GetPinnedRepositoriesAsync(cancellationToken);
        if (!pinned.IsSuccess && pinned.Error != GitHubErrors.PinnedNotSupported)
        {
            LogPinsFailed(pinned.Error.Code);
            return pinned.Error.Code;
        }

        // Without a token GitHub can't tell us, so nothing counts as pinned. Pins of other
        // people's repositories are ignored: only the account's own are synchronized.
        var positions = (pinned.IsSuccess ? pinned.Value : [])
            .Select((fullName, index) => (fullName, position: index + 1))
            .ToDictionary(pin => pin.fullName, pin => pin.position, StringComparer.OrdinalIgnoreCase);

        foreach (var repository in active)
        {
            repository.SetPinnedPosition(positions.TryGetValue(repository.FullName, out var position) ? position : null);
        }

        return null;
    }

    private async Task<(int Refreshed, int Pending, string? ErrorCode)> RefreshDetailsAsync(
        IReadOnlyList<SourceRepository> active, GitHubSyncOptions settings, DateTimeOffset now, CancellationToken cancellationToken)
    {
        int refreshed = 0, pending = 0;
        string? errorCode = null;

        var stale = active
            .Where(repository => repository.DetailsAreStale(now, settings.DetailsMaxAge))
            .OrderByDescending(repository => repository.PushedAtUtc)
            .ThenBy(repository => repository.Name, StringComparer.Ordinal);

        foreach (var repository in stale)
        {
            var complete = true;

            var languages = await github.GetLanguagesAsync(repository.Name, cancellationToken);
            if (languages.IsSuccess)
            {
                repository.UpdateLanguages(languages.Value.Select(language =>
                    new RepositoryLanguage(language.Name, language.Bytes, language.Percentage)));
            }
            else if (Stop(languages.Error, out complete))
            {
                break;
            }

            var commits = await github.GetRecentCommitsAsync(repository.Name, settings.RecentCommitCount, cancellationToken);
            if (commits.IsSuccess)
            {
                repository.UpdateRecentCommits(commits.Value.Select(commit => new RepositoryCommit(
                    commit.Sha, commit.Message, commit.AuthorName, commit.AuthorLogin, commit.CommittedAtUtc, commit.HtmlUrl)));
            }
            else if (Stop(commits.Error, out complete))
            {
                break;
            }

            var activity = await github.GetCommitActivityAsync(repository.Name, cancellationToken);
            if (activity.IsSuccess)
            {
                repository.UpdateCommitActivity(activity.Value.Select(week => new WeeklyCommitCount(week.WeekStart, week.Commits)));
            }
            else if (activity.Error == GitHubErrors.StatisticsPending)
            {
                // Not an error: GitHub started computing it. Keep the old activity; retry soon.
                pending++;
                complete = false;
            }
            else if (Stop(activity.Error, out complete))
            {
                break;
            }

            if (complete)
            {
                repository.MarkDetailsSynced(now);
                refreshed++;
            }
        }

        return (refreshed, pending, errorCode);

        // Keeps what was fetched so far. Rate limits and outages end the step: every further
        // request would fail the same way. Anything else (say a repository deleted mid-run)
        // only affects this repository.
        bool Stop(Error error, out bool complete)
        {
            complete = false;
            errorCode ??= error.Code;
            if (error.Code is "github.rate_limited" or "github.unavailable" or "github.unauthorized")
            {
                LogDetailsStopped(error.Code);
                return true;
            }

            LogDetailsFailed(error.Code);
            return false;
        }
    }

    private async Task RecordRunAsync(GitHubSyncResult result, GitHubSyncOptions settings, CancellationToken cancellationToken)
    {
        runs.Add(RepositorySyncRun.Record(
            result.StartedAtUtc,
            result.FinishedAtUtc,
            result.Outcome!.Value,
            result.Counts,
            result.ErrorCode,
            github.CurrentRateLimit?.Remaining));
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await runs.DeleteAllButLatestAsync(settings.RunHistoryLimit, cancellationToken);

        if (result.Outcome != RepositorySyncOutcome.Failed)
        {
            // Readers get the new data on their next request instead of after the cache expires.
            await cache.RemoveByTagAsync(CacheTag, cancellationToken);
        }
    }

    private static SourceRepositoryInfo ToInfo(GitHubRepository remote) => new(
        remote.Name,
        remote.FullName,
        remote.Description,
        remote.HtmlUrl,
        remote.Homepage,
        remote.PrimaryLanguage,
        remote.Topics,
        remote.Statistics.Stars,
        remote.Statistics.Forks,
        remote.Statistics.OpenIssues,
        remote.Statistics.SizeKilobytes,
        remote.IsFork,
        remote.IsArchived,
        remote.DefaultBranch,
        remote.CreatedAtUtc,
        remote.PushedAtUtc);

    private void LogResult(GitHubSyncResult result, TimeSpan duration)
    {
        var counts = result.Counts;
        switch (result.Outcome)
        {
            case null:
                LogSkipped();
                break;
            case RepositorySyncOutcome.Succeeded:
                LogSucceeded(counts.Added, counts.Updated, counts.Unchanged, counts.Removed, counts.DetailsRefreshed,
                    github.CurrentRateLimit?.Remaining, duration.TotalMilliseconds);
                break;
            case RepositorySyncOutcome.Partial:
                LogPartial(result.ErrorCode!, counts.Added, counts.Updated, counts.Unchanged, counts.Removed,
                    counts.DetailsRefreshed, github.CurrentRateLimit?.Remaining, duration.TotalMilliseconds);
                break;
            default:
                LogFailed(result.ErrorCode!, duration.TotalMilliseconds);
                break;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "GitHub repository added: {Repository}")]
    private partial void LogRepositoryAdded(string repository);

    [LoggerMessage(Level = LogLevel.Debug, Message = "GitHub repository updated: {Repository}")]
    private partial void LogRepositoryUpdated(string repository);

    [LoggerMessage(Level = LogLevel.Information, Message = "GitHub repository no longer public, marked removed: {Repository}")]
    private partial void LogRepositoryRemoved(string repository);

    [LoggerMessage(Level = LogLevel.Warning, Message = "GitHub pins could not be read ({ErrorCode}); keeping the previous pins")]
    private partial void LogPinsFailed(string errorCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "GitHub repository details stopped early ({ErrorCode}); the rest are refreshed next run")]
    private partial void LogDetailsStopped(string errorCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "GitHub repository details could not be refreshed ({ErrorCode})")]
    private partial void LogDetailsFailed(string errorCode);

    [LoggerMessage(Level = LogLevel.Debug, Message = "GitHub sync skipped: GitHub:Username is not set")]
    private partial void LogSkipped();

    [LoggerMessage(Level = LogLevel.Information,
        Message = "GitHub sync succeeded: {Added} added, {Updated} updated, {Unchanged} unchanged, {Removed} removed, details refreshed for {DetailsRefreshed}; {RateLimitRemaining} requests left; {DurationMs:F0} ms")]
    private partial void LogSucceeded(int added, int updated, int unchanged, int removed, int detailsRefreshed, int? rateLimitRemaining, double durationMs);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "GitHub sync partially succeeded ({ErrorCode}): {Added} added, {Updated} updated, {Unchanged} unchanged, {Removed} removed, details refreshed for {DetailsRefreshed}; {RateLimitRemaining} requests left; {DurationMs:F0} ms")]
    private partial void LogPartial(string errorCode, int added, int updated, int unchanged, int removed, int detailsRefreshed, int? rateLimitRemaining, double durationMs);

    [LoggerMessage(Level = LogLevel.Warning, Message = "GitHub sync failed ({ErrorCode}) after {DurationMs:F0} ms; stored repositories are unchanged")]
    private partial void LogFailed(string errorCode, double durationMs);
}
