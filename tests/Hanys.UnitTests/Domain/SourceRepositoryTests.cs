using Hanys.Domain.Common;
using Hanys.Domain.Entities;
using Hanys.Domain.Enums;

namespace Hanys.UnitTests.Domain;

public sealed class SourceRepositoryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Pushed = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    private static SourceRepositoryInfo Info(
        string name = "hanys", string? description = "A project.", int stars = 1, DateTimeOffset? pushed = null, Uri? homepage = null) => new(
        name, $"octo-dev/{name}", description, new Uri($"https://github.com/octo-dev/{name}"), homepage, "C#", ["dotnet", "dotnet", " "],
        stars, 0, 0, 10, false, false, "main", new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero), pushed ?? Pushed);

    [Fact]
    public void Create_keeps_GitHubs_data_and_cleans_topics()
    {
        var repository = SourceRepository.Create(42, Info(), Now);

        Assert.Equal(42, repository.GitHubId);
        Assert.Equal("octo-dev/hanys", repository.FullName);
        Assert.Equal(["dotnet"], repository.Topics);
        Assert.Equal(Now, repository.FirstSyncedAtUtc);
        Assert.Equal(Now, repository.LastSyncedAtUtc);
        Assert.Null(repository.DetailsSyncedAtUtc);
        Assert.False(repository.IsRemoved);
    }

    [Fact]
    public void Long_descriptions_are_shortened_rather_than_rejected()
    {
        var repository = SourceRepository.Create(1, Info(description: new string('x', 5000)), Now);

        Assert.Equal(SourceRepository.DescriptionMaxLength, repository.Description!.Length);
        Assert.EndsWith("…", repository.Description);
    }

    [Fact]
    public void An_overlong_homepage_is_dropped()
    {
        var repository = SourceRepository.Create(1, Info(homepage: new Uri("https://example.com/" + new string('a', 600))), Now);

        Assert.Null(repository.Homepage);
    }

    [Fact]
    public void Update_reports_whether_anything_changed()
    {
        var repository = SourceRepository.Create(1, Info(), Now);

        Assert.False(repository.Update(Info(), Now.AddHours(1)));
        Assert.Equal(Now.AddHours(1), repository.LastSyncedAtUtc);
        Assert.True(repository.Update(Info(stars: 2), Now.AddHours(2)));
        Assert.True(repository.Update(Info(description: null), Now.AddHours(3)));
    }

    [Fact]
    public void A_removed_repository_loses_its_pin_and_is_restored_by_an_update()
    {
        var repository = SourceRepository.Create(1, Info(), Now);
        repository.SetPinnedPosition(1);

        Assert.True(repository.MarkRemoved(Now));
        Assert.False(repository.MarkRemoved(Now.AddHours(1)));
        Assert.Null(repository.PinnedPosition);

        Assert.True(repository.Update(Info(), Now.AddHours(2)));
        Assert.False(repository.IsRemoved);
    }

    [Fact]
    public void Details_go_stale_after_a_push_or_the_max_age()
    {
        var repository = SourceRepository.Create(1, Info(), Now);
        Assert.True(repository.DetailsAreStale(Now, TimeSpan.FromDays(1)));

        repository.MarkDetailsSynced(Now);
        Assert.False(repository.DetailsAreStale(Now.AddHours(23), TimeSpan.FromDays(1)));
        Assert.True(repository.DetailsAreStale(Now.AddDays(1), TimeSpan.FromDays(1)));

        repository.Update(Info(pushed: Pushed.AddDays(1)), Now.AddHours(1));
        Assert.True(repository.DetailsAreStale(Now.AddHours(1), TimeSpan.FromDays(1)));
    }

    [Fact]
    public void Details_are_kept_in_display_order()
    {
        var repository = SourceRepository.Create(1, Info(), Now);
        var url = new Uri("https://github.com/octo-dev/hanys/commit/a");

        repository.UpdateLanguages([new("CSS", 10, 10), new("C#", 90, 90)]);
        repository.UpdateRecentCommits([new("a", "old", null, null, Now.AddDays(-2), url), new("b", "new", null, null, Now, url)]);
        repository.UpdateCommitActivity([new(new DateOnly(2026, 11, 29), 1), new(new DateOnly(2026, 11, 22), 2)]);

        Assert.Equal(["C#", "CSS"], repository.Languages.Select(language => language.Name));
        Assert.Equal(["b", "a"], repository.RecentCommits.Select(commit => commit.Sha));
        Assert.Equal(new DateOnly(2026, 11, 22), repository.CommitActivity[0].WeekStart);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void GitHub_id_must_be_positive(long id) =>
        Assert.Throws<DomainValidationException>(() => SourceRepository.Create(id, Info(), Now));

    [Fact]
    public void Pinned_positions_start_at_one() =>
        Assert.Throws<DomainValidationException>(() => SourceRepository.Create(1, Info(), Now).SetPinnedPosition(0));
}

public sealed class RepositorySyncRunTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_run_records_its_counts_and_duration()
    {
        var run = RepositorySyncRun.Record(Now, Now.AddSeconds(4), RepositorySyncOutcome.Succeeded,
            new RepositorySyncCounts(1, 2, 3, 4, 5), null, 4990);

        Assert.Equal(TimeSpan.FromSeconds(4), run.Duration);
        Assert.Equal((1, 2, 3, 4, 5), (run.Added, run.Updated, run.Unchanged, run.Removed, run.DetailsRefreshed));
        Assert.Equal(4990, run.RateLimitRemaining);
    }

    [Fact]
    public void Outcome_and_error_code_must_agree()
    {
        Assert.Throws<DomainValidationException>(() =>
            RepositorySyncRun.Record(Now, Now, RepositorySyncOutcome.Succeeded, RepositorySyncCounts.None, "github.unavailable", null));
        Assert.Throws<DomainValidationException>(() =>
            RepositorySyncRun.Record(Now, Now, RepositorySyncOutcome.Failed, RepositorySyncCounts.None, null, null));
    }

    [Fact]
    public void A_run_cannot_finish_before_it_started() =>
        Assert.Throws<DomainValidationException>(() =>
            RepositorySyncRun.Record(Now, Now.AddSeconds(-1), RepositorySyncOutcome.Succeeded, RepositorySyncCounts.None, null, null));
}
