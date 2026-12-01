using Hanys.Application.Common;
using Hanys.Application.Features.GitHubSync;
using Hanys.Application.Interfaces.GitHub;
using Hanys.Domain.Enums;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Hanys.UnitTests.Application;

public sealed class GitHubSynchronizerTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeGitHubService _github = new();
    private readonly InMemorySourceRepositoryRepository _repositories = new();
    private readonly InMemoryRepositorySyncRunRepository _runs = new();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly FakeHybridCache _cache = new();
    private readonly GitHubSyncState _state = new();
    private readonly FakeTimeProvider _time = new(Start);
    private readonly GitHubSyncOptions _options = new() { RunHistoryLimit = 3 };

    private GitHubSynchronizer CreateSynchronizer() => new(
        _github, _repositories, _runs, _unitOfWork, _cache, _state, Options.Create(_options), _time,
        NullLogger<GitHubSynchronizer>.Instance);

    private Task<GitHubSyncResult> SyncAsync() => CreateSynchronizer().SyncAsync(CancellationToken.None);

    // ---- Repository list ----------------------------------------------------------------------

    [Fact]
    public async Task New_repositories_are_added_with_their_details()
    {
        _github.Return(FakeGitHubService.Repo(1, "hanys", stars: 3), FakeGitHubService.Repo(2, "notes"));
        _github.Languages["hanys"] = Result<IReadOnlyList<GitHubLanguageShare>>.Success([new("C#", 900, 90), new("CSS", 100, 10)]);
        _github.Activity["hanys"] = Result<IReadOnlyList<GitHubWeeklyCommits>>.Success([new(new DateOnly(2026, 11, 22), 4)]);

        var result = await SyncAsync();

        Assert.Equal(RepositorySyncOutcome.Succeeded, result.Outcome);
        Assert.Equal(new(Added: 2, Updated: 0, Unchanged: 0, Removed: 0, DetailsRefreshed: 2), result.Counts);
        var hanys = _repositories.Single("hanys");
        Assert.Equal(1, hanys.GitHubId);
        Assert.Equal(3, hanys.Stars);
        Assert.Equal(["C#", "CSS"], hanys.Languages.Select(language => language.Name));
        Assert.Equal(4, Assert.Single(hanys.CommitActivity).Commits);
        Assert.NotNull(hanys.DetailsSyncedAtUtc);
    }

    [Fact]
    public async Task A_second_run_with_nothing_new_changes_nothing_and_fetches_no_details()
    {
        _github.Return(FakeGitHubService.Repo(1, "hanys"));
        await SyncAsync();
        _github.DetailCalls.Clear();

        _time.Advance(TimeSpan.FromHours(1));
        var result = await SyncAsync();

        Assert.Equal(new(Added: 0, Updated: 0, Unchanged: 1, Removed: 0, DetailsRefreshed: 0), result.Counts);
        Assert.Empty(_github.DetailCalls);
    }

    [Fact]
    public async Task Renamed_repositories_are_matched_by_GitHub_id()
    {
        _github.Return(FakeGitHubService.Repo(1, "old-name"));
        await SyncAsync();

        _github.Return(FakeGitHubService.Repo(1, "new-name"));
        var result = await SyncAsync();

        Assert.Equal(1, result.Counts.Updated);
        Assert.Equal("new-name", Assert.Single(_repositories.Items).Name);
    }

    [Fact]
    public async Task A_push_refreshes_details_for_that_repository_only()
    {
        _github.Return(FakeGitHubService.Repo(1, "hanys"), FakeGitHubService.Repo(2, "notes"));
        await SyncAsync();
        _github.DetailCalls.Clear();

        _github.Return(FakeGitHubService.Repo(1, "hanys", pushedAt: Start.AddMinutes(30)), FakeGitHubService.Repo(2, "notes"));
        var result = await SyncAsync();

        Assert.Equal(1, result.Counts.DetailsRefreshed);
        Assert.Equal(["languages:hanys", "commits:hanys", "activity:hanys"], _github.DetailCalls);
    }

    [Fact]
    public async Task Details_are_refreshed_once_they_are_older_than_the_max_age()
    {
        _github.Return(FakeGitHubService.Repo(1, "hanys"));
        await SyncAsync();

        _time.Advance(_options.DetailsMaxAge);
        var result = await SyncAsync();

        Assert.Equal(1, result.Counts.DetailsRefreshed);
    }

    [Fact]
    public async Task Repositories_that_disappear_are_marked_removed_and_come_back_if_they_return()
    {
        _github.Return(FakeGitHubService.Repo(1, "hanys"), FakeGitHubService.Repo(2, "secret"));
        await SyncAsync();

        _github.Return(FakeGitHubService.Repo(1, "hanys"));
        var removed = await SyncAsync();

        Assert.Equal(1, removed.Counts.Removed);
        Assert.True(_repositories.Single("secret").IsRemoved);

        _github.Return(FakeGitHubService.Repo(1, "hanys"), FakeGitHubService.Repo(2, "secret"));
        var restored = await SyncAsync();

        Assert.Equal(1, restored.Counts.Updated);
        Assert.False(_repositories.Single("secret").IsRemoved);
        Assert.Equal(2, _repositories.Items.Count);
    }

    [Fact]
    public async Task A_failed_listing_changes_nothing_and_is_recorded()
    {
        _github.Return(FakeGitHubService.Repo(1, "hanys"));
        await SyncAsync();

        _github.Repositories = GitHubErrors.Unavailable;
        var result = await SyncAsync();

        Assert.Equal(RepositorySyncOutcome.Failed, result.Outcome);
        Assert.Equal("github.unavailable", result.ErrorCode);
        Assert.False(_repositories.Single("hanys").IsRemoved);
        Assert.Equal(RepositorySyncOutcome.Failed, _runs.Items[^1].Outcome);
        Assert.Equal(1, _state.ConsecutiveFailures);
    }

    [Fact]
    public async Task Without_configuration_the_run_is_skipped_and_not_recorded()
    {
        _github.IsConfigured = false;

        var result = await SyncAsync();

        Assert.True(result.Skipped);
        Assert.Empty(_runs.Items);
        Assert.Equal(0, _state.ConsecutiveFailures);
    }

    // ---- Pins ---------------------------------------------------------------------------------

    [Fact]
    public async Task Pins_set_positions_and_ignore_other_owners()
    {
        _github.Return(FakeGitHubService.Repo(1, "hanys"), FakeGitHubService.Repo(2, "notes"));
        _github.Pinned = Result<IReadOnlyList<string>>.Success(["someone/else", "OCTO-DEV/notes", "octo-dev/hanys"]);

        await SyncAsync();

        Assert.Equal(2, _repositories.Single("notes").PinnedPosition);
        Assert.Equal(3, _repositories.Single("hanys").PinnedPosition);
    }

    [Fact]
    public async Task Pins_that_fail_to_load_are_kept_and_the_run_is_partial()
    {
        _github.Return(FakeGitHubService.Repo(1, "hanys"));
        _github.Pinned = Result<IReadOnlyList<string>>.Success(["octo-dev/hanys"]);
        await SyncAsync();

        _github.Pinned = GitHubErrors.Unavailable;
        var result = await SyncAsync();

        Assert.Equal(RepositorySyncOutcome.Partial, result.Outcome);
        Assert.Equal(1, _repositories.Single("hanys").PinnedPosition);
    }

    [Fact]
    public async Task Without_a_token_nothing_is_pinned_and_the_run_still_succeeds()
    {
        _github.Return(FakeGitHubService.Repo(1, "hanys"));
        _github.Pinned = GitHubErrors.PinnedNotSupported;

        var result = await SyncAsync();

        Assert.Equal(RepositorySyncOutcome.Succeeded, result.Outcome);
        Assert.Null(_repositories.Single("hanys").PinnedPosition);
    }

    // ---- Detail failures ----------------------------------------------------------------------

    [Fact]
    public async Task A_rate_limit_stops_detail_fetching_but_keeps_the_list()
    {
        _github.Return(FakeGitHubService.Repo(1, "newest", pushedAt: Start.AddDays(-1)), FakeGitHubService.Repo(2, "older", pushedAt: Start.AddDays(-9)));
        _github.Commits["newest"] = GitHubErrors.RateLimited(Start.AddMinutes(20));
        _github.CurrentRateLimit = new GitHubRateLimit("core", 60, 0, Start.AddMinutes(20));

        var result = await SyncAsync();

        Assert.Equal(RepositorySyncOutcome.Partial, result.Outcome);
        Assert.Equal("github.rate_limited", result.ErrorCode);
        Assert.Equal(Start.AddMinutes(20), result.RetryAtUtc);
        Assert.Equal(2, result.Counts.Added);
        Assert.Equal(0, result.Counts.DetailsRefreshed);
        Assert.Equal(["languages:newest", "commits:newest"], _github.DetailCalls); // stopped; "older" not tried
        Assert.Null(_repositories.Single("newest").DetailsSyncedAtUtc); // so it's retried next run
    }

    [Fact]
    public async Task One_missing_repository_does_not_stop_the_others()
    {
        _github.Return(FakeGitHubService.Repo(1, "gone", pushedAt: Start.AddDays(-1)), FakeGitHubService.Repo(2, "fine", pushedAt: Start.AddDays(-2)));
        _github.Languages["gone"] = GitHubErrors.NotFound;

        var result = await SyncAsync();

        Assert.Equal(RepositorySyncOutcome.Partial, result.Outcome);
        Assert.Equal(1, result.Counts.DetailsRefreshed);
        Assert.NotNull(_repositories.Single("fine").DetailsSyncedAtUtc);
    }

    [Fact]
    public async Task Statistics_still_being_computed_are_retried_without_failing_the_run()
    {
        _github.Return(FakeGitHubService.Repo(1, "hanys"));
        _github.Activity["hanys"] = GitHubErrors.StatisticsPending;

        var first = await SyncAsync();

        Assert.Equal(RepositorySyncOutcome.Succeeded, first.Outcome);
        Assert.Equal(1, first.PendingStatistics);
        Assert.Null(_repositories.Single("hanys").DetailsSyncedAtUtc);

        _github.Activity["hanys"] = Result<IReadOnlyList<GitHubWeeklyCommits>>.Success([new(new DateOnly(2026, 11, 22), 2)]);
        var second = await SyncAsync();

        Assert.Equal(1, second.Counts.DetailsRefreshed);
        Assert.Single(_repositories.Single("hanys").CommitActivity);
    }

    // ---- Status, history and cache ------------------------------------------------------------

    [Fact]
    public async Task Runs_are_recorded_and_history_is_pruned()
    {
        _github.Return(FakeGitHubService.Repo(1, "hanys"));
        _github.CurrentRateLimit = new GitHubRateLimit("core", 5000, 4990, Start.AddHours(1));

        for (var i = 0; i < 5; i++)
        {
            await SyncAsync();
        }

        Assert.Equal(3, _runs.Items.Count);
        Assert.Equal(4990, _runs.Items[^1].RateLimitRemaining);
    }

    [Fact]
    public async Task Successful_runs_clear_the_cache_and_failed_runs_keep_it()
    {
        _github.Return(FakeGitHubService.Repo(1, "hanys"));
        await SyncAsync();
        Assert.Equal([GitHubSynchronizer.CacheTag], _cache.RemovedTags);

        _github.Repositories = GitHubErrors.Unavailable;
        await SyncAsync();
        Assert.Single(_cache.RemovedTags);
    }

    [Fact]
    public async Task State_tracks_running_success_and_failures()
    {
        _github.Return(FakeGitHubService.Repo(1, "hanys"));
        await SyncAsync();

        var snapshot = _state.Snapshot();
        Assert.False(snapshot.IsRunning);
        Assert.Equal(Start, snapshot.LastSucceededAtUtc);
        Assert.Equal(0, snapshot.ConsecutiveFailures);

        _github.Repositories = GitHubErrors.Unavailable;
        await SyncAsync();
        await SyncAsync();
        Assert.Equal(2, _state.ConsecutiveFailures);
        Assert.Equal(Start, _state.Snapshot().LastSucceededAtUtc);
    }

    [Fact]
    public async Task A_crash_is_recorded_in_the_state_and_rethrown()
    {
        _github.Return(FakeGitHubService.Repo(1, "hanys"));
        _unitOfWork.FailNextSaveWith = new InvalidOperationException("database down");

        await Assert.ThrowsAsync<InvalidOperationException>(SyncAsync);

        Assert.False(_state.Snapshot().IsRunning);
        Assert.Equal(1, _state.ConsecutiveFailures);
    }
}
