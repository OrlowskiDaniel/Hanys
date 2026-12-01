using Hanys.Application.Interfaces.GitHub;
using Hanys.Application.Interfaces.Persistence;
using Hanys.Contracts.Responses;
using Hanys.Domain.Entities;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Options;

namespace Hanys.Application.Features.GitHubSync;

public interface IRepositoryQueries
{
    /// <summary>
    /// Synchronized public repositories: pinned first in pinned order, then most recently pushed.
    /// The profile README repository is left out.
    /// Served from cache; the database is read at most once per sync or cache period.
    /// </summary>
    Task<IReadOnlyList<RepositoryResponse>> GetRepositoriesAsync(CancellationToken cancellationToken = default);

    /// <summary>Synchronization status. Not cached: it's for operators, and it changes during a run.</summary>
    Task<GitHubSyncStatusResponse> GetSyncStatusAsync(CancellationToken cancellationToken = default);
}

internal sealed class RepositoryQueries(
    ISourceRepositoryRepository repositories,
    IRepositorySyncRunRepository runs,
    HybridCache cache,
    GitHubSyncState state,
    IGitHubService github,
    IOptions<GitHubSyncOptions> options) : IRepositoryQueries
{
    internal const string RepositoriesCacheKey = "github:repositories";

    public async Task<IReadOnlyList<RepositoryResponse>> GetRepositoriesAsync(CancellationToken cancellationToken = default)
    {
        var entryOptions = new HybridCacheEntryOptions
        {
            Expiration = options.Value.CacheDuration,
            LocalCacheExpiration = options.Value.CacheDuration
        };

        // HybridCache also stops a stampede: concurrent misses share one database query.
        return await cache.GetOrCreateAsync(
            RepositoriesCacheKey,
            async token => (await repositories.ListActiveAsync(token))
                .Where(repository => !IsProfileReadme(repository))
                .OrderBy(repository => repository.PinnedPosition ?? int.MaxValue)
                .ThenByDescending(repository => repository.PushedAtUtc)
                .ThenBy(repository => repository.Name, StringComparer.OrdinalIgnoreCase)
                .Select(ToResponse)
                .ToList(),
            entryOptions,
            [GitHubSynchronizer.CacheTag],
            cancellationToken);
    }

    public async Task<GitHubSyncStatusResponse> GetSyncStatusAsync(CancellationToken cancellationToken = default)
    {
        var snapshot = state.Snapshot();
        var lastRun = await runs.GetLatestAsync(cancellationToken);
        var count = await repositories.CountActiveAsync(cancellationToken);

        var stateName = !options.Value.Enabled ? "Disabled"
            : !github.IsConfigured ? "NotConfigured"
            : snapshot.IsRunning ? "Running"
            : "Idle";

        return new GitHubSyncStatusResponse(
            stateName,
            snapshot.RunningSinceUtc,
            lastRun is null ? null : new GitHubSyncRunResponse(
                lastRun.StartedAtUtc,
                lastRun.FinishedAtUtc,
                lastRun.Outcome.ToString(),
                lastRun.Added,
                lastRun.Updated,
                lastRun.Unchanged,
                lastRun.Removed,
                lastRun.DetailsRefreshed,
                lastRun.ErrorCode,
                lastRun.RateLimitRemaining),
            snapshot.LastSucceededAtUtc,
            snapshot.NextRunAtUtc,
            snapshot.ConsecutiveFailures,
            count);
    }

    /// <summary>
    /// GitHub shows the README of a repository named after the account (<c>octo/octo</c>) on the
    /// profile page. It's profile text, not a project, so it isn't listed.
    /// </summary>
    internal static bool IsProfileReadme(SourceRepository repository) =>
        repository.FullName.Split('/') is [var owner, var name] && string.Equals(owner, name, StringComparison.OrdinalIgnoreCase);

    private static RepositoryResponse ToResponse(SourceRepository repository) => new(
        repository.Name,
        repository.FullName,
        repository.DisplayDescription,
        repository.HtmlUrl.AbsoluteUri,
        repository.Homepage?.AbsoluteUri,
        repository.PrimaryLanguage,
        repository.Topics.ToList(),
        repository.Stars,
        repository.Forks,
        repository.OpenIssues,
        repository.IsFork,
        repository.IsArchived,
        repository.PinnedPosition,
        repository.CreatedOnGitHubAtUtc,
        repository.PushedAtUtc,
        repository.Languages.Select(language => new RepositoryLanguageResponse(language.Name, language.Percentage)).ToList(),
        repository.RecentCommits
            .Select(commit => new RepositoryCommitResponse(
                commit.Sha, commit.Message, commit.AuthorLogin ?? commit.AuthorName, commit.CommittedAtUtc, commit.Url.AbsoluteUri))
            .ToList(),
        repository.CommitActivity.Select(week => new WeeklyCommitsResponse(week.WeekStart, week.Commits)).ToList(),
        repository.LastSyncedAtUtc);
}
