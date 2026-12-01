using Hanys.Application.Features.GitHubSync;
using Hanys.Domain.Entities;
using Hanys.Domain.Enums;
using Microsoft.Extensions.Options;

namespace Hanys.UnitTests.Application;

public sealed class GitHubSyncScheduleTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly GitHubSyncOptions Options = new(); // 1 h interval, 1 min retry delay

    private static GitHubSyncResult Result(
        RepositorySyncOutcome outcome, string? errorCode = null, int pending = 0, DateTimeOffset? retryAt = null) =>
        new(outcome, RepositorySyncCounts.None, errorCode, pending, retryAt, Now, Now);

    [Fact]
    public void A_successful_run_waits_the_interval() =>
        Assert.Equal(TimeSpan.FromHours(1), GitHubSyncSchedule.NextDelay(Result(RepositorySyncOutcome.Succeeded), 0, Options, Now));

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 4)]
    [InlineData(6, 32)]
    [InlineData(7, 60)] // capped at the interval
    [InlineData(500, 60)]
    public void Failures_back_off_up_to_the_interval(int failures, int expectedMinutes) =>
        Assert.Equal(TimeSpan.FromMinutes(expectedMinutes),
            GitHubSyncSchedule.NextDelay(Result(RepositorySyncOutcome.Failed, "github.unavailable"), failures, Options, Now));

    [Fact]
    public void A_crash_backs_off_too() =>
        Assert.Equal(TimeSpan.FromMinutes(1), GitHubSyncSchedule.NextDelay(null, 1, Options, Now));

    [Fact]
    public void A_rate_limit_waits_for_the_reset()
    {
        var result = Result(RepositorySyncOutcome.Partial, "github.rate_limited", retryAt: Now.AddMinutes(20));

        Assert.Equal(TimeSpan.FromMinutes(20) + GitHubSyncSchedule.ResetMargin, GitHubSyncSchedule.NextDelay(result, 0, Options, Now));
    }

    [Theory]
    [InlineData(-5, 1)]   // reset already passed: still wait the retry delay
    [InlineData(300, 60)] // reset beyond the interval: the normal interval
    public void A_rate_limit_wait_is_bounded(int resetInMinutes, int expectedMinutes)
    {
        var result = Result(RepositorySyncOutcome.Failed, "github.rate_limited", retryAt: Now.AddMinutes(resetInMinutes));

        Assert.Equal(TimeSpan.FromMinutes(expectedMinutes), GitHubSyncSchedule.NextDelay(result, 1, Options, Now));
    }

    [Fact]
    public void Pending_statistics_get_a_quick_follow_up() =>
        Assert.Equal(Options.RetryDelay, GitHubSyncSchedule.NextDelay(Result(RepositorySyncOutcome.Succeeded, pending: 2), 0, Options, Now));

    [Fact]
    public void Default_options_are_valid() => Assert.Empty(new GitHubSyncOptions().Validate());

    [Fact]
    public void Too_frequent_syncs_are_rejected() =>
        Assert.Contains(new GitHubSyncOptions { Interval = TimeSpan.FromMinutes(1) }.Validate(), error => error.Contains("Interval"));
}

public sealed class RepositoryQueriesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly InMemorySourceRepositoryRepository _repositories = new();
    private readonly InMemoryRepositorySyncRunRepository _runs = new();
    private readonly FakeHybridCache _cache = new();
    private readonly GitHubSyncState _state = new();
    private readonly FakeGitHubService _github = new();
    private readonly GitHubSyncOptions _options = new();

    private RepositoryQueries CreateQueries() =>
        new(_repositories, _runs, _cache, _state, _github, Microsoft.Extensions.Options.Options.Create(_options));

    private SourceRepository Add(string name, DateTimeOffset pushedAt, int? pinned = null)
    {
        var remote = FakeGitHubService.Repo(_repositories.Items.Count + 1, name, pushedAt);
        var repository = SourceRepository.Create(remote.Id, new SourceRepositoryInfo(
            remote.Name, remote.FullName, remote.Description, remote.HtmlUrl, remote.Homepage, remote.PrimaryLanguage,
            remote.Topics, 0, 0, 0, 0, false, false, "main", remote.CreatedAtUtc, remote.PushedAtUtc), Now);
        repository.SetPinnedPosition(pinned);
        _repositories.Add(repository);
        return repository;
    }

    [Fact]
    public async Task Pinned_come_first_then_most_recently_pushed_and_removed_are_hidden()
    {
        Add("old", Now.AddDays(-30));
        Add("recent", Now.AddDays(-1));
        Add("pinned-second", Now.AddDays(-60), pinned: 2);
        Add("pinned-first", Now.AddDays(-90), pinned: 1);
        Add("deleted", Now).MarkRemoved(Now);

        var repositories = await CreateQueries().GetRepositoriesAsync();

        Assert.Equal(["pinned-first", "pinned-second", "recent", "old"], repositories.Select(repository => repository.Name));
    }

    [Fact]
    public async Task The_profile_readme_repository_is_not_listed()
    {
        Add("hanys", Now);
        Add("octo-dev", Now); // octo-dev/octo-dev

        var repositories = await CreateQueries().GetRepositoriesAsync();

        Assert.Equal(["hanys"], repositories.Select(repository => repository.Name));
    }

    [Fact]
    public async Task The_list_is_cached_until_a_sync_clears_it()
    {
        Add("hanys", Now);
        var queries = CreateQueries();

        await queries.GetRepositoriesAsync();
        await queries.GetRepositoriesAsync();
        Assert.Equal(1, _repositories.ActiveListQueries);

        await _cache.RemoveByTagAsync(GitHubSynchronizer.CacheTag);
        await queries.GetRepositoriesAsync();
        Assert.Equal(2, _repositories.ActiveListQueries);
    }

    [Fact]
    public async Task Status_combines_live_state_and_the_last_stored_run()
    {
        Add("hanys", Now);
        _runs.Add(RepositorySyncRun.Record(Now, Now.AddSeconds(3), RepositorySyncOutcome.Partial,
            new RepositorySyncCounts(1, 0, 0, 0, 0), "github.rate_limited", 0));
        _state.ScheduleNext(Now.AddMinutes(20));

        var status = await CreateQueries().GetSyncStatusAsync();

        Assert.Equal("Idle", status.State);
        Assert.Equal("Partial", status.LastRun!.Outcome);
        Assert.Equal("github.rate_limited", status.LastRun.ErrorCode);
        Assert.Equal(Now.AddMinutes(20), status.NextRunAtUtc);
        Assert.Equal(1, status.RepositoryCount);
    }

    [Theory]
    [InlineData(false, true, false, "Disabled")]
    [InlineData(true, false, false, "NotConfigured")]
    [InlineData(true, true, true, "Running")]
    public async Task Status_state_names(bool enabled, bool configured, bool running, string expected)
    {
        _options.Enabled = enabled;
        _github.IsConfigured = configured;
        if (running)
        {
            _state.MarkStarted(Now);
        }

        Assert.Equal(expected, (await CreateQueries().GetSyncStatusAsync()).State);
    }
}
