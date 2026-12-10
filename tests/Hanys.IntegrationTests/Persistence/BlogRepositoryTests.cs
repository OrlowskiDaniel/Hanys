using Hanys.Application.Common;
using Hanys.Application.Features.Blog;
using Hanys.Application.Interfaces.Persistence;
using Hanys.Contracts.Requests;
using Hanys.Domain.Entities;
using Hanys.Domain.ValueObjects;
using Hanys.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;

namespace Hanys.IntegrationTests.Persistence;

/// <summary>
/// The blog against a real PostgreSQL. The database is shared by the collection, so every test
/// tags its posts with a unique marker and only looks at those.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class BlogRepositoryTests(PostgresFixture postgres) : IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly string _marker = Guid.NewGuid().ToString("N")[..10];
    private ServiceProvider _services = null!;
    private readonly List<AsyncServiceScope> _scopes = [];

    public async Task InitializeAsync()
    {
        _services = postgres.CreateServices();
        await _services.InitializeDatabaseAsync();
    }

    public async Task DisposeAsync()
    {
        foreach (var scope in _scopes)
        {
            await scope.DisposeAsync();
        }

        await _services.DisposeAsync();
    }

    private BlogPost NewPost(string name, int hoursAfterStart = 0, string category = "Programming") =>
        BlogPost.Create($"{name} {_marker}", Slug.Create($"{name}-{_marker}"), "Summary.",
            "Some **Markdown** body.", category, Start.AddHours(hoursAfterStart));

    private async Task SaveAsync(params BlogPost[] posts)
    {
        var (repository, unitOfWork) = Resolve<IBlogPostRepository>();
        foreach (var post in posts)
        {
            repository.Add(post);
        }

        await unitOfWork.SaveChangesAsync();
    }

    private async Task<List<string>> ListMineAsync(bool publishedOnly) =>
        (await Resolve<IBlogPostRepository>().Repository.ListSummariesAsync(publishedOnly))
            .Where(summary => summary.Slug.Value.EndsWith(_marker, StringComparison.Ordinal))
            .Select(summary => summary.Slug.Value[..^(_marker.Length + 1)])
            .ToList();

    [Fact]
    public async Task Posts_round_trip_with_every_field()
    {
        var post = NewPost("roundtrip", category: "Życie Codzienne");
        post.Publish(Start.AddHours(1));
        post.SetPinned(true);
        await SaveAsync(post);

        var loaded = await Resolve<IBlogPostRepository>().Repository.GetBySlugAsync(post.Slug);

        Assert.NotNull(loaded);
        Assert.Equal((post.Title, post.Content, "Życie Codzienne", "zycie-codzienne", true, Start.AddHours(1), 1),
            (loaded.Title, loaded.Content, loaded.Category, loaded.CategorySlug.Value, loaded.IsPinned, loaded.PublishedAtUtc!.Value, loaded.ReadingMinutes));
    }

    [Fact]
    public async Task Summaries_list_pinned_first_then_drafts_then_newest_published()
    {
        var old = NewPost("old");
        old.Publish(Start.AddHours(1));
        var recent = NewPost("recent");
        recent.Publish(Start.AddHours(5));
        var pinned = NewPost("pinned");
        pinned.Publish(Start.AddHours(2));
        pinned.SetPinned(true);
        var draft = NewPost("draft", hoursAfterStart: 3);
        await SaveAsync(old, recent, pinned, draft);

        Assert.Equal(["pinned", "recent", "old"], await ListMineAsync(publishedOnly: true));
        Assert.Equal(["pinned", "draft", "recent", "old"], await ListMineAsync(publishedOnly: false));
    }

    [Fact]
    public async Task Updates_and_deletes_are_saved()
    {
        var post = NewPost("editable");
        await SaveAsync(post);

        var (repository, unitOfWork) = Resolve<IBlogPostRepository>();
        var tracked = await repository.GetByIdAsync(post.Id);
        Assert.NotNull(tracked);
        tracked.UpdateDetails("New title", tracked.Slug, "New summary.", "New body.", "Cooking", Start.AddDays(1));
        await unitOfWork.SaveChangesAsync();

        var (verifier, verifierUnitOfWork) = Resolve<IBlogPostRepository>();
        var updated = await verifier.GetByIdAsync(post.Id);
        Assert.Equal(("New title", "cooking"), (updated!.Title, updated.CategorySlug.Value));

        verifier.Remove(updated);
        await verifierUnitOfWork.SaveChangesAsync();
        Assert.False(await Resolve<IBlogPostRepository>().Repository.SlugExistsAsync(post.Slug));
    }

    [Fact]
    public async Task Duplicate_slugs_violate_the_unique_index()
    {
        var (repository, unitOfWork) = Resolve<IBlogPostRepository>();
        repository.Add(NewPost("twin"));
        repository.Add(NewPost("twin"));

        var exception = await Assert.ThrowsAsync<UniqueConstraintViolationException>(() => unitOfWork.SaveChangesAsync());
        Assert.Equal("ix_blog_posts_slug", exception.ConstraintName);
    }

    [Fact]
    public async Task Service_end_to_end_hides_drafts_from_readers()
    {
        var blog = Resolve<IBlogService>().Repository;
        var draft = await blog.CreateAsync(new SaveBlogPostRequest(
            $"Secret {_marker}", null, "Not yet.", "Draft body.", "Ideas", IsPinned: false, IsPublished: false));
        Assert.True(draft.IsSuccess, draft.Error?.Message);

        Assert.Equal("blog.not_found", (await Resolve<IBlogService>().Repository.GetPublishedBySlugAsync(draft.Value.Slug)).Error!.Code);

        Assert.True((await Resolve<IBlogService>().Repository.SetPublishedAsync(draft.Value.Id, true)).IsSuccess);
        Assert.True((await Resolve<IBlogService>().Repository.GetPublishedBySlugAsync(draft.Value.Slug)).IsSuccess);
    }

    private (TService Repository, IUnitOfWork UnitOfWork) Resolve<TService>()
        where TService : notnull
    {
        var scope = _services.CreateAsyncScope();
        _scopes.Add(scope);
        return (scope.ServiceProvider.GetRequiredService<TService>(),
            scope.ServiceProvider.GetRequiredService<IUnitOfWork>());
    }
}
