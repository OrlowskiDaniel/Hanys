using Bunit;
using Hanys.Application.Features.GitHubSync;
using Hanys.Contracts.Responses;
using Hanys.Web.Components.Pages;
using Hanys.Web.Components.Repositories;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Hanys.IntegrationTests.Components;

public sealed class RepositoriesTests : BunitContext
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeRepositoryQueries _queries = new();

    public RepositoriesTests()
    {
        Services.AddSingleton<IRepositoryQueries>(_queries);
        Services.AddSingleton<TimeProvider>(new FakeTimeProvider(Now));
        Services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        Services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
    }

    internal static RepositoryResponse Repo(
        string name,
        string? description = "A useful thing.",
        IReadOnlyList<RepositoryLanguageResponse>? languages = null,
        int? pinned = null,
        bool fork = false,
        bool archived = false,
        string? homepage = null,
        IReadOnlyList<RepositoryCommitResponse>? commits = null,
        IReadOnlyList<WeeklyCommitsResponse>? activity = null,
        string? primaryLanguage = "C#") => new(
        name, $"octo-dev/{name}", description, $"https://github.com/octo-dev/{name}", homepage, primaryLanguage,
        ["dotnet", "homelab"], Stars: 1234, Forks: 3, OpenIssues: 0, fork, archived, pinned,
        Now.AddYears(-1), Now.AddDays(-5),
        languages ?? [new("C#", 80), new("CSS", 20)],
        commits ?? [new("abc1234", "Add repository cards", "octo-dev", Now.AddDays(-2), $"https://github.com/octo-dev/{name}/commit/abc1234")],
        activity ?? [],
        Now.AddMinutes(-10));

    // ---- Page states ----------------------------------------------------------------------

    [Fact]
    public void Shows_every_repository_in_the_order_given()
    {
        _queries.Repositories = [Repo("pinned-one", pinned: 1), Repo("hanys"), Repo("notes")];

        var page = Render<Projects>();

        Assert.Equal(["pinned-one", "hanys", "notes"], page.FindAll(".repo-name a").Select(a => a.TextContent.Split('(')[0].Trim()));
        Assert.Contains("03", page.Find(".project-count").TextContent);
        Assert.Contains("REPOSITORIES", page.Find(".project-count").TextContent);
        Assert.Equal("Synced 10 min ago", page.Find(".repo-synced").TextContent.Trim());
    }

    [Fact]
    public void Shows_only_the_first_pinned_repository_as_a_3D_model()
    {
        _queries.Repositories = [Repo("hanys"), Repo("pinned-two", pinned: 2), Repo("pinned-one", pinned: 1)];

        var page = Render<Projects>();

        var model = Assert.Single(page.FindAll("portfolio-model"));
        Assert.Contains("\"name\":\"pinned-one\"", model.GetAttribute("config"));
        Assert.Equal(3, page.FindAll(".repo-name a").Count); // every repository still gets its card
    }

    [Fact]
    public void Shows_an_empty_state_before_the_first_sync()
    {
        var page = Render<Projects>();

        Assert.Contains("No repositories yet", page.Find(".repo-section .dash-state").TextContent);
        Assert.Empty(page.FindAll(".project-count"));
    }

    [Fact]
    public void Shows_an_error_state_and_keeps_the_rest_of_the_page_when_loading_fails()
    {
        _queries.Fail = true;

        var page = Render<Projects>();

        var error = page.Find(".repo-section .dash-state.is-error");
        Assert.Equal("alert", error.GetAttribute("role"));
        Assert.DoesNotContain("database", error.TextContent, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Hanys", page.Find(".project-card").TextContent); // featured project still shown
    }

    [Fact]
    public void Loads_the_list_once()
    {
        _queries.Repositories = [Repo("hanys")];

        Render<Projects>();

        Assert.Equal(1, _queries.Calls);
    }

    // ---- Card ---------------------------------------------------------------------------------

    [Fact]
    public void A_card_shows_description_links_and_statistics()
    {
        var card = Render<RepositoryCard>(p => p.Add(c => c.Repository, Repo("hanys", homepage: "https://hanys.example")));

        Assert.Equal("A useful thing.", card.Find(".repo-description").TextContent);

        var name = card.Find(".repo-name a");
        Assert.Equal("https://github.com/octo-dev/hanys", name.GetAttribute("href"));
        Assert.Equal("_blank", name.GetAttribute("target"));
        Assert.Contains("noopener", name.GetAttribute("rel"));

        var links = card.FindAll(".repo-links a");
        Assert.Equal(["https://hanys.example", "https://github.com/octo-dev/hanys"], links.Select(a => a.GetAttribute("href")));
        Assert.All(links, link => Assert.Contains("noopener", link.GetAttribute("rel")));

        var stats = card.Find(".repo-stats").TextContent;
        Assert.Contains("1.2k", card.Find(".repo-stars").TextContent);
        Assert.Contains("3", card.Find(".repo-forks").TextContent);
        Assert.Contains("Last push", stats);
        Assert.Contains("5 days ago", stats);
    }

    [Fact]
    public void Zero_stars_and_forks_are_not_shown()
    {
        var card = Render<RepositoryCard>(p => p.Add(c => c.Repository, Repo("quiet") with { Stars = 0, Forks = 0 }));

        Assert.Empty(card.FindAll(".repo-stars"));
        Assert.Empty(card.FindAll(".repo-forks"));
        Assert.Contains("Last push", card.Find(".repo-stats").TextContent);
    }

    [Fact]
    public void A_missing_description_says_so()
    {
        var card = Render<RepositoryCard>(p => p.Add(c => c.Repository, Repo("bare", description: null)));

        Assert.Contains("is-empty", card.Find(".repo-description").ClassList);
    }

    [Fact]
    public void No_homepage_means_only_the_repository_link()
    {
        var card = Render<RepositoryCard>(p => p.Add(c => c.Repository, Repo("hanys")));

        Assert.Single(card.FindAll(".repo-links a"));
    }

    [Fact]
    public void Language_tags_show_shares_and_summarise_the_rest()
    {
        var card = Render<RepositoryCard>(p => p.Add(c => c.Repository, Repo("web", languages:
        [
            new("CSS", 50), new("HTML", 33.6), new("JavaScript", 10.2), new("C#", 6.1), new("Shell", 0.05), new("Dockerfile", 0.05)
        ])));

        var tags = card.FindAll(".repo-language-tags li").Select(tag => tag.TextContent.Trim()).ToList();
        Assert.Equal(5, tags.Count);
        Assert.StartsWith("CSS", tags[0]);
        Assert.EndsWith("50%", tags[0]);
        Assert.EndsWith("6.1%", tags[3]);
        Assert.Equal("+2 more", tags[4]);
        Assert.Equal("Shell, Dockerfile", card.Find(".repo-language-tags li.is-more").GetAttribute("title"));
        Assert.Equal(6, card.FindAll(".repo-language-bar i").Count);
        Assert.Contains("background: #178600", card.FindAll(".repo-language-tags li i")[3].GetAttribute("style")); // GitHub's C# green
    }

    [Fact]
    public void Without_language_details_the_primary_language_is_shown()
    {
        var card = Render<RepositoryCard>(p => p.Add(c => c.Repository, Repo("new", languages: [], primaryLanguage: "Go")));

        Assert.Equal("Go", card.Find(".repo-language-tags li").TextContent.Trim());
    }

    [Fact]
    public void A_repository_with_no_languages_has_no_tags()
    {
        var card = Render<RepositoryCard>(p => p.Add(c => c.Repository, Repo("empty", languages: [], primaryLanguage: null)));

        Assert.Empty(card.FindAll(".repo-languages"));
    }

    [Fact]
    public void Badges_mark_pinned_forked_and_archived_repositories()
    {
        var card = Render<RepositoryCard>(p => p.Add(c => c.Repository, Repo("old", pinned: 2, fork: true, archived: true)));

        Assert.Equal(["Pinned", "Fork", "Archived"], card.FindAll(".repo-badge").Select(badge => badge.TextContent));
        Assert.Contains("is-pinned", card.Find(".repo-card").ClassList);
    }

    [Fact]
    public void The_latest_commit_links_to_GitHub()
    {
        var card = Render<RepositoryCard>(p => p.Add(c => c.Repository, Repo("hanys")));

        var latest = card.Find(".repo-latest");
        Assert.Equal("https://github.com/octo-dev/hanys/commit/abc1234", latest.QuerySelector("a")!.GetAttribute("href"));
        Assert.Contains("Add repository cards", latest.TextContent);
        Assert.Contains("2 days ago", latest.TextContent);
    }

    [Fact]
    public void No_commits_means_no_latest_commit_line()
    {
        var card = Render<RepositoryCard>(p => p.Add(c => c.Repository, Repo("empty", commits: [])));

        Assert.Empty(card.FindAll(".repo-latest"));
    }

    // ---- Commit activity ----------------------------------------------------------------------

    [Fact]
    public void The_sparkline_draws_the_last_26_weeks_with_an_accessible_summary()
    {
        // 30 weeks: the 4 oldest fall outside the window.
        var start = new DateOnly(2026, 5, 3);
        var activity = Enumerable.Range(0, 30).Select(i => new WeeklyCommitsResponse(start.AddDays(7 * i), i < 4 ? 50 : i == 29 ? 6 : 0)).ToList();

        var chart = Render<CommitSparkline>(p => p.Add(c => c.Activity, activity));

        var bars = chart.FindAll("rect");
        Assert.Equal(26, bars.Count);
        Assert.Equal(25, bars.Count(bar => bar.ClassList.Contains("is-empty")));
        Assert.Equal("6 commits", bars[^1].TextContent.Trim());
        Assert.Equal("6 commits in the last 6 months", chart.Find("svg").GetAttribute("aria-label"));
        Assert.Equal("img", chart.Find("svg").GetAttribute("role"));
    }

    [Fact]
    public void A_repository_without_activity_shows_a_flat_line()
    {
        var chart = Render<CommitSparkline>(p => p.Add(c => c.Activity, []));

        Assert.Equal(26, chart.FindAll("rect.is-empty").Count);
        Assert.Equal("No commits in the last 6 months", chart.Find("figcaption").TextContent);
    }

    // ---- Formatting ---------------------------------------------------------------------------

    [Theory]
    [InlineData(0, "today")]
    [InlineData(1, "yesterday")]
    [InlineData(5, "5 days ago")]
    [InlineData(20, "2 weeks ago")]
    [InlineData(45, "6 weeks ago")]
    [InlineData(70, "2 months ago")]
    [InlineData(200, "6 months ago")]
    [InlineData(400, "a year ago")]
    [InlineData(1000, "2 years ago")]
    public void Ages_read_naturally(int days, string expected) =>
        Assert.Equal(expected, RepositoryFormat.Ago(Now.AddDays(-days), Now));

    [Theory]
    [InlineData(7, "7")]
    [InlineData(1234, "1.2k")]
    [InlineData(1000, "1k")]
    [InlineData(15678, "15k")]
    public void Counts_are_compact(int value, string expected) => Assert.Equal(expected, RepositoryFormat.Count(value));

    [Theory]
    [InlineData(50.0, "50%")]
    [InlineData(6.25, "6.3%")]
    [InlineData(0.04, "<0.1%")]
    public void Percentages_are_compact(double value, string expected) => Assert.Equal(expected, RepositoryFormat.Percent(value));

    [Fact]
    public void Unknown_languages_get_a_stable_palette_colour()
    {
        var color = RepositoryFormat.LanguageColor("Zig-Like-Lang");

        Assert.StartsWith("var(--", color);
        Assert.Equal(color, RepositoryFormat.LanguageColor("zig-like-lang"));
    }

    private sealed class FakeRepositoryQueries : IRepositoryQueries
    {
        public IReadOnlyList<RepositoryResponse> Repositories { get; set; } = [];

        public bool Fail { get; set; }

        public int Calls { get; private set; }

        public Task<IReadOnlyList<RepositoryResponse>> GetRepositoriesAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            return Fail ? throw new InvalidOperationException("database is down") : Task.FromResult(Repositories);
        }

        public Task<GitHubSyncStatusResponse> GetSyncStatusAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
