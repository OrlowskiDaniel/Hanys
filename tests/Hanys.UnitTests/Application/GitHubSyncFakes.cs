using Hanys.Application.Common;
using Hanys.Application.Interfaces.GitHub;
using Hanys.Application.Interfaces.Persistence;
using Hanys.Domain.Entities;
using Microsoft.Extensions.Caching.Hybrid;

namespace Hanys.UnitTests.Application;

/// <summary>An IGitHubService whose answers the test controls. Per-repository answers default to
/// empty successes.</summary>
internal sealed class FakeGitHubService : IGitHubService
{
    public bool IsConfigured { get; set; } = true;

    public Result<IReadOnlyList<GitHubRepository>> Repositories { get; set; } = Result<IReadOnlyList<GitHubRepository>>.Success([]);

    public Result<IReadOnlyList<string>> Pinned { get; set; } = Result<IReadOnlyList<string>>.Success([]);

    public Dictionary<string, Result<IReadOnlyList<GitHubLanguageShare>>> Languages { get; } = [];

    public Dictionary<string, Result<IReadOnlyList<GitHubCommit>>> Commits { get; } = [];

    public Dictionary<string, Result<IReadOnlyList<GitHubWeeklyCommits>>> Activity { get; } = [];

    /// <summary>Every per-repository call, as "endpoint:repository".</summary>
    public List<string> DetailCalls { get; } = [];

    public GitHubRateLimit? CurrentRateLimit { get; set; }

    public static GitHubRepository Repo(long id, string name, DateTimeOffset? pushedAt = null, int stars = 0, string? description = "Desc") => new(
        id, name, $"octo-dev/{name}", description, new Uri($"https://github.com/octo-dev/{name}"), null, "C#", ["dotnet"],
        new GitHubRepositoryStatistics(stars, 0, 0, 10), IsFork: false, IsArchived: false, "main",
        new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero),
        pushedAt ?? new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero));

    public void Return(params GitHubRepository[] repositories) =>
        Repositories = Result<IReadOnlyList<GitHubRepository>>.Success(repositories);

    public Task<Result<IReadOnlyList<GitHubRepository>>> GetPublicRepositoriesAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(IsConfigured ? Repositories : Result<IReadOnlyList<GitHubRepository>>.Failure(GitHubErrors.NotConfigured));

    public Task<Result<IReadOnlyList<string>>> GetPinnedRepositoriesAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(Pinned);

    public Task<Result<IReadOnlyList<GitHubLanguageShare>>> GetLanguagesAsync(string repository, CancellationToken cancellationToken = default)
    {
        DetailCalls.Add("languages:" + repository);
        return Task.FromResult(Languages.GetValueOrDefault(repository) ?? Result<IReadOnlyList<GitHubLanguageShare>>.Success([]));
    }

    public Task<Result<IReadOnlyList<GitHubCommit>>> GetRecentCommitsAsync(string repository, int count = 10, CancellationToken cancellationToken = default)
    {
        DetailCalls.Add("commits:" + repository);
        return Task.FromResult(Commits.GetValueOrDefault(repository) ?? Result<IReadOnlyList<GitHubCommit>>.Success([]));
    }

    public Task<Result<IReadOnlyList<GitHubWeeklyCommits>>> GetCommitActivityAsync(string repository, CancellationToken cancellationToken = default)
    {
        DetailCalls.Add("activity:" + repository);
        return Task.FromResult(Activity.GetValueOrDefault(repository) ?? Result<IReadOnlyList<GitHubWeeklyCommits>>.Success([]));
    }
}

internal sealed class InMemorySourceRepositoryRepository : ISourceRepositoryRepository
{
    public List<SourceRepository> Items { get; } = [];

    public int ActiveListQueries { get; private set; }

    public Task<IReadOnlyList<SourceRepository>> ListAllForSyncAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<SourceRepository>>(Items.ToList());

    public Task<IReadOnlyList<SourceRepository>> ListActiveAsync(CancellationToken cancellationToken = default)
    {
        ActiveListQueries++;
        return Task.FromResult<IReadOnlyList<SourceRepository>>(Items.Where(repository => !repository.IsRemoved).ToList());
    }

    public Task<int> CountActiveAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(Items.Count(repository => !repository.IsRemoved));

    public Task<SourceRepository?> GetByGitHubIdAsync(long gitHubId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Items.SingleOrDefault(repository => repository.GitHubId == gitHubId));

    public void Add(SourceRepository repository) => Items.Add(repository);

    public SourceRepository Single(string name) => Items.Single(repository => repository.Name == name);
}

internal sealed class InMemoryRepositorySyncRunRepository : IRepositorySyncRunRepository
{
    public List<RepositorySyncRun> Items { get; } = [];

    public void Add(RepositorySyncRun run) => Items.Add(run);

    public Task<RepositorySyncRun?> GetLatestAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(Items.LastOrDefault());

    public Task<int> DeleteAllButLatestAsync(int keep, CancellationToken cancellationToken = default)
    {
        var excess = Math.Max(0, Items.Count - keep);
        Items.RemoveRange(0, excess);
        return Task.FromResult(excess);
    }
}

/// <summary>A minimal in-memory HybridCache: caches by key, and records tag invalidations.</summary>
internal sealed class FakeHybridCache : HybridCache
{
    private readonly Dictionary<string, (object? Value, string[] Tags)> _entries = [];

    public List<string> RemovedTags { get; } = [];

    public override async ValueTask<T> GetOrCreateAsync<TState, T>(
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask<T>> factory,
        HybridCacheEntryOptions? options = null,
        IEnumerable<string>? tags = null,
        CancellationToken cancellationToken = default)
    {
        if (_entries.TryGetValue(key, out var entry))
        {
            return (T)entry.Value!;
        }

        var value = await factory(state, cancellationToken);
        _entries[key] = (value, tags?.ToArray() ?? []);
        return value;
    }

    public override ValueTask SetAsync<T>(string key, T value, HybridCacheEntryOptions? options = null,
        IEnumerable<string>? tags = null, CancellationToken cancellationToken = default)
    {
        _entries[key] = (value, tags?.ToArray() ?? []);
        return ValueTask.CompletedTask;
    }

    public override ValueTask RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        _entries.Remove(key);
        return ValueTask.CompletedTask;
    }

    public override ValueTask RemoveByTagAsync(string tag, CancellationToken cancellationToken = default)
    {
        RemovedTags.Add(tag);
        foreach (var key in _entries.Where(entry => entry.Value.Tags.Contains(tag)).Select(entry => entry.Key).ToList())
        {
            _entries.Remove(key);
        }

        return ValueTask.CompletedTask;
    }
}
