using Hanys.Application.Common;
using Hanys.Application.Features.Audit;
using Hanys.Application.Features.Blog;
using Hanys.Application.Interfaces.Persistence;
using Hanys.Contracts.Requests;
using Hanys.Domain.Entities;
using Hanys.Domain.ValueObjects;
using Microsoft.Extensions.Time.Testing;

namespace Hanys.UnitTests.Application;

public sealed class BlogServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private readonly InMemoryBlogPostRepository _posts = new();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly FakeTimeProvider _time = new(Now);
    private readonly InMemoryAuditLogRepository _audit = new();
    private readonly BlogService _service;

    public BlogServiceTests() =>
        _service = new BlogService(_posts, _unitOfWork, new AuditTrail(_audit, new FixedActor(), _time), _time);

    private static SaveBlogPostRequest Valid(
        string title = "My first post",
        string? slug = null,
        string category = "Programming",
        bool pinned = false,
        bool published = true) =>
        new(title, slug, "A short summary.", "# Hello\n\nSome **Markdown**.", category, pinned, published);

    private async Task<Guid> CreateAsync(SaveBlogPostRequest request)
    {
        var result = await _service.CreateAsync(request);
        Assert.True(result.IsSuccess, result.Error?.Message);
        return result.Value.Id;
    }

    [Fact]
    public async Task Create_derives_the_slug_from_the_title_when_blank()
    {
        var result = await _service.CreateAsync(Valid(title: "Żurek: my grandma's recipe", slug: "  "));

        Assert.Equal("zurek-my-grandma-s-recipe", result.Value.Slug);
        Assert.Equal(1, _unitOfWork.SaveCount);
    }

    [Fact]
    public async Task Create_publishes_and_pins_when_asked()
    {
        var result = await _service.CreateAsync(Valid(pinned: true, published: true));

        Assert.True(result.Value.IsPinned);
        Assert.Equal(Now, result.Value.PublishedAtUtc);
        Assert.Equal((AuditActions.BlogPostCreated, "my-first-post"), (_audit.Items.Single().Action, _audit.Items.Single().Target));
    }

    [Fact]
    public async Task Create_as_draft_leaves_it_unpublished()
    {
        var result = await _service.CreateAsync(Valid(published: false));

        Assert.False(result.Value.IsPublished);
        Assert.Contains("draft", _audit.Items.Single().Details, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Create_reports_every_invalid_field_at_once()
    {
        var result = await _service.CreateAsync(new SaveBlogPostRequest("", "Not A Slug!", " ", null, "???", false, false));

        Assert.Equal(ErrorType.Validation, result.Error!.Type);
        Assert.Equal(["category", "content", "slug", "summary", "title"], result.Error.Fields!.Keys.Order());
        Assert.Empty(_posts.Items);
        Assert.Equal(0, _unitOfWork.SaveCount);
    }

    [Fact]
    public async Task Create_asks_for_a_slug_when_the_title_has_no_letters()
    {
        var result = await _service.CreateAsync(Valid(title: "???"));

        Assert.Equal(["slug"], result.Error!.Fields!.Keys);
    }

    [Fact]
    public async Task Create_returns_conflict_when_the_slug_exists()
    {
        await CreateAsync(Valid());

        var result = await _service.CreateAsync(Valid());

        Assert.Equal("blog.slug_taken", result.Error!.Code);
    }

    [Fact]
    public async Task Create_returns_conflict_when_a_concurrent_save_takes_the_slug()
    {
        _unitOfWork.FailNextSaveWith = new UniqueConstraintViolationException("ix_blog_posts_slug", new Exception());

        var result = await _service.CreateAsync(Valid());

        Assert.Equal(ErrorType.Conflict, result.Error!.Type);
    }

    [Fact]
    public async Task Public_reads_never_see_drafts()
    {
        await CreateAsync(Valid(title: "Live"));
        await CreateAsync(Valid(title: "Secret", published: false));

        Assert.Equal(["live"], (await _service.ListPublishedAsync()).Select(post => post.Slug));
        Assert.True((await _service.GetPublishedBySlugAsync("live")).IsSuccess);
        Assert.Equal(ErrorType.NotFound, (await _service.GetPublishedBySlugAsync("secret")).Error!.Type);
        Assert.Equal(2, (await _service.ListAllAsync()).Count);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("not a slug!")]
    public async Task Unknown_or_malformed_slugs_are_not_found(string slug) =>
        Assert.Equal("blog.not_found", (await _service.GetPublishedBySlugAsync(slug)).Error!.Code);

    [Fact]
    public async Task Pinned_posts_come_first_then_newest()
    {
        await CreateAsync(Valid(title: "Old"));
        _time.Advance(TimeSpan.FromDays(1));
        await CreateAsync(Valid(title: "Pinned old", pinned: true));
        _time.Advance(TimeSpan.FromDays(1));
        await CreateAsync(Valid(title: "New"));

        var slugs = (await _service.ListPublishedAsync()).Select(post => post.Slug);

        Assert.Equal(["pinned-old", "new", "old"], slugs);
    }

    [Fact]
    public async Task Categories_differing_in_case_share_the_most_recently_edited_label()
    {
        await CreateAsync(Valid(title: "One", category: "cooking"));
        _time.Advance(TimeSpan.FromMinutes(1));
        await CreateAsync(Valid(title: "Two", category: "Cooking"));
        await CreateAsync(Valid(title: "Three", category: "Homelab"));

        var posts = await _service.ListPublishedAsync();
        var categories = BlogCategories.From(posts);

        Assert.All(posts.Where(post => post.CategorySlug == "cooking"), post => Assert.Equal("Cooking", post.Category));
        Assert.Equal([("Cooking", "cooking", 2), ("Homelab", "homelab", 1)],
            categories.Select(category => (category.Name, category.Slug, category.PostCount)));
    }

    [Fact]
    public async Task Update_changes_fields_keeps_publish_date_and_audits()
    {
        var id = await CreateAsync(Valid());
        _time.Advance(TimeSpan.FromHours(2));

        var result = await _service.UpdateAsync(id, Valid(title: "Renamed", slug: "renamed", category: "Research"));

        Assert.Equal(("renamed", "Research", Now, Now.AddHours(2)),
            (result.Value.Slug, result.Value.Category, result.Value.PublishedAtUtc!.Value, result.Value.UpdatedAtUtc));
        var entry = _audit.Items.Last();
        Assert.Equal((AuditActions.BlogPostUpdated, "Renamed (renamed from my-first-post)"), (entry.Action, entry.Details));
    }

    [Fact]
    public async Task Update_can_unpublish_and_records_it()
    {
        var id = await CreateAsync(Valid());

        var result = await _service.UpdateAsync(id, Valid(published: false));

        Assert.False(result.Value.IsPublished);
        Assert.Equal([AuditActions.BlogPostCreated, AuditActions.BlogPostUpdated, AuditActions.BlogPostUnpublished],
            _audit.Items.Select(entry => entry.Action));
    }

    [Fact]
    public async Task Update_to_another_posts_slug_is_a_conflict()
    {
        await CreateAsync(Valid(title: "Taken"));
        var id = await CreateAsync(Valid(title: "Mine"));

        var result = await _service.UpdateAsync(id, Valid(slug: "taken"));

        Assert.Equal("blog.slug_taken", result.Error!.Code);
    }

    [Fact]
    public async Task Update_unknown_post_is_not_found() =>
        Assert.Equal(ErrorType.NotFound, (await _service.UpdateAsync(Guid.NewGuid(), Valid())).Error!.Type);

    [Fact]
    public async Task Pin_and_publish_toggles_save_and_audit_only_real_changes()
    {
        var id = await CreateAsync(Valid(published: false));
        var saves = _unitOfWork.SaveCount;

        Assert.True((await _service.SetPinnedAsync(id, true)).IsSuccess);
        Assert.True((await _service.SetPinnedAsync(id, true)).IsSuccess); // already pinned: nothing to do
        Assert.True((await _service.SetPublishedAsync(id, true)).IsSuccess);
        Assert.True((await _service.SetPinnedAsync(id, false)).IsSuccess);

        var post = (await _service.GetByIdAsync(id)).Value;
        Assert.False(post.IsPinned);
        Assert.True(post.IsPublished);
        Assert.Equal(saves + 3, _unitOfWork.SaveCount);
        Assert.Equal([AuditActions.BlogPostPinned, AuditActions.BlogPostPublished, AuditActions.BlogPostUnpinned],
            _audit.Items.Skip(1).Select(entry => entry.Action));
    }

    [Fact]
    public async Task Toggles_on_unknown_posts_are_not_found()
    {
        Assert.Equal(ErrorType.NotFound, (await _service.SetPinnedAsync(Guid.NewGuid(), true)).Error!.Type);
        Assert.Equal(ErrorType.NotFound, (await _service.SetPublishedAsync(Guid.NewGuid(), true)).Error!.Type);
    }

    [Fact]
    public async Task Delete_removes_the_post_and_audits()
    {
        var id = await CreateAsync(Valid());

        Assert.True((await _service.DeleteAsync(id)).IsSuccess);
        Assert.Empty(_posts.Items);
        Assert.Equal(AuditActions.BlogPostDeleted, _audit.Items.Last().Action);
        Assert.Equal("blog.not_found", (await _service.DeleteAsync(id)).Error!.Code);
    }
}

internal sealed class InMemoryBlogPostRepository : IBlogPostRepository
{
    public List<BlogPost> Items { get; } = [];

    public Task<BlogPost?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        Task.FromResult(Items.SingleOrDefault(post => post.Id == id));

    public Task<BlogPost?> GetBySlugAsync(Slug slug, CancellationToken cancellationToken = default) =>
        Task.FromResult(Items.SingleOrDefault(post => post.Slug == slug));

    /// <summary>Same order as PostgreSQL: pinned first, then drafts (NULLs first), then newest published.</summary>
    public Task<IReadOnlyList<BlogPostSummary>> ListSummariesAsync(bool publishedOnly, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<BlogPostSummary>>(Items
            .Where(post => !publishedOnly || post.IsPublished)
            .OrderByDescending(post => post.IsPinned)
            .ThenByDescending(post => post.PublishedAtUtc ?? DateTimeOffset.MaxValue)
            .ThenByDescending(post => post.UpdatedAtUtc)
            .Select(post => new BlogPostSummary(post.Id, post.Title, post.Slug, post.Summary, post.Category, post.CategorySlug,
                post.IsPinned, post.PublishedAtUtc, post.ReadingMinutes, post.UpdatedAtUtc))
            .ToList());

    public Task<bool> SlugExistsAsync(Slug slug, CancellationToken cancellationToken = default) =>
        Task.FromResult(Items.Any(post => post.Slug == slug));

    public void Add(BlogPost post) => Items.Add(post);

    public void Remove(BlogPost post) => Items.Remove(post);
}
