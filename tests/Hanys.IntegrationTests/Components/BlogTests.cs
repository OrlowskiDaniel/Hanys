using Bunit;
using Bunit.TestDoubles;
using Hanys.Application.Common;
using Hanys.Application.Features.Blog;
using Hanys.Contracts.Requests;
using Hanys.Contracts.Responses;
using Hanys.Web.Components.Blog;
using Hanys.Web.Components.Pages;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hanys.IntegrationTests.Components;

public sealed class BlogTests : BunitContext
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeBlogService _blog = new();

    public BlogTests()
    {
        Services.AddSingleton<IBlogService>(_blog);
        Services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        Services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
    }

    private static BlogPostSummaryResponse Summary(string slug, string category = "Programming", bool pinned = false, int daysAgo = 0) => new(
        Guid.NewGuid(), $"Title {slug}", slug, $"About {slug}.", category, category.ToLowerInvariant(), pinned,
        Now.AddDays(-daysAgo), 3, Now.AddDays(-daysAgo));

    private static BlogPostResponse Full(string slug, string content) => new(
        Guid.NewGuid(), $"Title {slug}", slug, "Summary.", content, "Cooking", "cooking", false, Now, 1, Now, Now);

    private void NavigateTo(string url) => Services.GetRequiredService<BunitNavigationManager>().NavigateTo(url);

    // ---- List page -------------------------------------------------------------------------

    [Fact]
    public void Pinned_posts_get_their_own_section_above_the_rest()
    {
        _blog.Published = [Summary("pinned", pinned: true), Summary("new"), Summary("old", daysAgo: 3)];

        var page = Render<BlogIndex>();

        var sections = page.FindAll(".blog-section");
        Assert.Equal(2, sections.Count);
        Assert.Contains("Pinned", sections[0].QuerySelector(".blog-section-title")!.TextContent, StringComparison.Ordinal);
        Assert.Equal(["/blog/pinned"], sections[0].QuerySelectorAll(".blog-card-title a").Select(a => a.GetAttribute("href")));
        Assert.Equal(["/blog/new", "/blog/old"], sections[1].QuerySelectorAll(".blog-card-title a").Select(a => a.GetAttribute("href")));
        Assert.Contains("03", page.Find(".project-count").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void Category_chips_show_counts_and_filter_through_the_url()
    {
        _blog.Published = [Summary("a", "Cooking"), Summary("b", "Cooking"), Summary("c", "Programming", pinned: true)];
        NavigateTo("/blog?category=cooking");

        var page = Render<BlogIndex>();

        var chips = page.FindAll(".blog-filter").Select(chip => chip.TextContent.Split().Where(word => word.Length > 0)).Select(words => string.Join(' ', words));
        Assert.Equal(["All 3", "Cooking 2", "Programming 1"], chips);
        Assert.Equal("page", page.Find(".blog-filter.is-active").GetAttribute("aria-current"));
        Assert.Contains("Cooking", page.Find(".blog-filter.is-active").TextContent, StringComparison.Ordinal);
        Assert.Equal(["/blog/a", "/blog/b"], page.FindAll(".blog-card-title a").Select(a => a.GetAttribute("href")));
    }

    [Fact]
    public void An_unknown_category_says_so()
    {
        _blog.Published = [Summary("a")];
        NavigateTo("/blog?category=knitting");

        var page = Render<BlogIndex>();

        Assert.Contains("No category called", page.Markup, StringComparison.Ordinal);
        Assert.Empty(page.FindAll(".blog-card"));
    }

    [Fact]
    public void Search_filters_by_title_summary_and_category()
    {
        _blog.Published = [Summary("pierogi", "Cooking"), Summary("blazor"), Summary("docker")];
        var page = Render<BlogIndex>();

        page.Find(".blog-search input").Input("PIEROGI");
        Assert.Equal(["/blog/pierogi"], page.FindAll(".blog-card-title a").Select(a => a.GetAttribute("href")));

        page.Find(".blog-search input").Input("nothing-matches");
        Assert.Contains("No posts match", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void Empty_blog_shows_a_friendly_state() =>
        Assert.Contains("Nothing here yet", Render<BlogIndex>().Markup, StringComparison.Ordinal);

    [Fact]
    public void A_failure_shows_an_error_instead_of_breaking_the_page()
    {
        _blog.Fail = true;

        Assert.Contains("couldn't be loaded", Render<BlogIndex>().Find("[role=alert]").TextContent, StringComparison.Ordinal);
    }

    // ---- Post page -------------------------------------------------------------------------

    [Fact]
    public void Post_page_renders_the_markdown()
    {
        _blog.Posts["pierogi"] = Full("pierogi", "## Dough\n\nMix **flour** and water.\n\n- one\n- two");

        var page = Render<BlogPostPage>(parameters => parameters.Add(p => p.Slug, "pierogi"));

        Assert.Equal("Title pierogi", page.Find("h1").TextContent);
        Assert.Equal("Dough", page.Find(".prose h2").TextContent);
        Assert.Equal("flour", page.Find(".prose strong").TextContent);
        Assert.Equal(2, page.FindAll(".prose li").Count);
        Assert.Equal("/blog?category=cooking", page.Find(".blog-category").GetAttribute("href"));
    }

    [Fact]
    public void Missing_or_draft_post_is_a_404()
    {
        var notFound = false;
        Services.GetRequiredService<NavigationManager>().OnNotFound += (_, _) => notFound = true;

        Render<BlogPostPage>(parameters => parameters.Add(p => p.Slug, "draft-or-missing"));

        Assert.True(notFound);
    }

    // ---- Markdown safety -------------------------------------------------------------------

    [Fact]
    public void Raw_html_is_shown_as_text_not_run()
    {
        var html = BlogMarkdown.Render("<script>alert(1)</script>\n\nHi <img src=x onerror=alert(1)>").Value;

        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<img", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("&lt;script&gt;", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[x](javascript:alert(1))")]
    [InlineData("[x](JavaScript:alert(1))")]
    [InlineData("[x](jav&#x61;script:alert(1))")]
    [InlineData("[x](data:text/html;base64,PHNjcmlwdD4=)")]
    [InlineData("![x](javascript:alert(1))")]
    [InlineData("<javascript:alert(1)>")]
    [InlineData("[x](vbscript:msgbox)")]
    public void Dangerous_links_are_neutralised(string markdown)
    {
        var html = BlogMarkdown.Render(markdown).Value;

        Assert.DoesNotContain("script:", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("data:", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Generic_attributes_cannot_add_event_handlers()
    {
        var html = BlogMarkdown.Render("# Title {onclick=alert(1)}\n\n[x](https://example.com){onmouseover=alert(1)}").Value;

        Assert.DoesNotContain("onclick=\"", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onmouseover=\"", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Safe_links_work_and_external_ones_open_in_a_new_tab()
    {
        var html = BlogMarkdown.Render("[ext](https://example.com) [rel](/blog/other) [anchor](#notes) [mail](mailto:me@example.com) ![pic](https://example.com/a.png)").Value;

        Assert.Contains("href=\"https://example.com\" target=\"_blank\" rel=\"noopener noreferrer\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/blog/other\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"#notes\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"mailto:me@example.com\"", html, StringComparison.Ordinal);
        Assert.Contains("loading=\"lazy\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Tables_task_lists_and_strikethrough_are_supported()
    {
        var html = BlogMarkdown.Render("| a | b |\n|---|---|\n| 1 | 2 |\n\n- [x] done\n- [ ] todo\n\n~~old~~").Value;

        Assert.Contains("<table>", html, StringComparison.Ordinal);
        Assert.Contains("type=\"checkbox\"", html, StringComparison.Ordinal);
        Assert.Contains("<del>old</del>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Category_tones_are_fixed_values_in_range()
    {
        // Pinned values: a change would recolor every category readers already know.
        Assert.Equal("tone-3", BlogFormat.Tone("programming"));
        Assert.Equal("tone-2", BlogFormat.Tone("cooking"));

        var tones = new[] { "homelab", "research", "ideas", "life", "music", "travel" }.Select(BlogFormat.Tone).ToList();
        Assert.All(tones, tone => Assert.Matches("^tone-[0-5]$", tone));
        Assert.True(tones.Distinct().Count() > 1);
    }

    private sealed class FakeBlogService : IBlogService
    {
        public IReadOnlyList<BlogPostSummaryResponse> Published { get; set; } = [];

        public Dictionary<string, BlogPostResponse> Posts { get; } = [];

        public bool Fail { get; set; }

        public Task<IReadOnlyList<BlogPostSummaryResponse>> ListPublishedAsync(CancellationToken cancellationToken = default) =>
            Fail ? throw new InvalidOperationException("Database down.") : Task.FromResult(Published);

        public Task<Result<BlogPostResponse>> GetPublishedBySlugAsync(string slug, CancellationToken cancellationToken = default) =>
            Task.FromResult(Posts.TryGetValue(slug, out var post)
                ? Result<BlogPostResponse>.Success(post)
                : Result<BlogPostResponse>.Failure(Hanys.Application.Common.Error.NotFound("blog.not_found", "Not found.")));

        public Task<IReadOnlyList<BlogPostSummaryResponse>> ListAllAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<Result<BlogPostResponse>> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<Result<BlogPostResponse>> CreateAsync(SaveBlogPostRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<Result<BlogPostResponse>> UpdateAsync(Guid id, SaveBlogPostRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<Result> SetPinnedAsync(Guid id, bool pinned, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<Result> SetPublishedAsync(Guid id, bool published, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<Result> DeleteAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
