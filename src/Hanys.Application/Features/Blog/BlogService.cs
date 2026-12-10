using Hanys.Application.Common;
using Hanys.Application.Features.Audit;
using Hanys.Application.Interfaces.Persistence;
using Hanys.Contracts.Requests;
using Hanys.Contracts.Responses;
using Hanys.Domain.Entities;
using Hanys.Domain.ValueObjects;

namespace Hanys.Application.Features.Blog;

/// <summary>
/// The blog. Public reads only ever see published posts; drafts and every write are for the
/// admin area.
/// </summary>
public interface IBlogService
{
    /// <summary>Published posts: pinned first, then newest first.</summary>
    Task<IReadOnlyList<BlogPostSummaryResponse>> ListPublishedAsync(CancellationToken cancellationToken = default);

    /// <summary>Every post for the admin area: pinned first; within each group drafts, then newest published.</summary>
    Task<IReadOnlyList<BlogPostSummaryResponse>> ListAllAsync(CancellationToken cancellationToken = default);

    /// <summary>A published post. Drafts and malformed slugs are reported as not found.</summary>
    Task<Result<BlogPostResponse>> GetPublishedBySlugAsync(string slug, CancellationToken cancellationToken = default);

    /// <summary>Any post, draft or published, for editing.</summary>
    Task<Result<BlogPostResponse>> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    /// <returns>The created post, a validation error, or a conflict if the slug is taken.</returns>
    Task<Result<BlogPostResponse>> CreateAsync(SaveBlogPostRequest request, CancellationToken cancellationToken = default);

    /// <returns>The updated post, not found, a validation error, or a conflict if the new slug is taken.</returns>
    Task<Result<BlogPostResponse>> UpdateAsync(Guid id, SaveBlogPostRequest request, CancellationToken cancellationToken = default);

    Task<Result> SetPinnedAsync(Guid id, bool pinned, CancellationToken cancellationToken = default);

    Task<Result> SetPublishedAsync(Guid id, bool published, CancellationToken cancellationToken = default);

    Task<Result> DeleteAsync(Guid id, CancellationToken cancellationToken = default);
}

internal sealed class BlogService(
    IBlogPostRepository posts,
    IUnitOfWork unitOfWork,
    AuditTrail audit,
    TimeProvider timeProvider) : IBlogService
{
    public async Task<IReadOnlyList<BlogPostSummaryResponse>> ListPublishedAsync(CancellationToken cancellationToken = default) =>
        ToResponses(await posts.ListSummariesAsync(publishedOnly: true, cancellationToken));

    public async Task<IReadOnlyList<BlogPostSummaryResponse>> ListAllAsync(CancellationToken cancellationToken = default) =>
        ToResponses(await posts.ListSummariesAsync(publishedOnly: false, cancellationToken));

    public async Task<Result<BlogPostResponse>> GetPublishedBySlugAsync(string slug, CancellationToken cancellationToken = default) =>
        Slug.TryCreate(slug, out var parsed) && await posts.GetBySlugAsync(parsed, cancellationToken) is { IsPublished: true } post
            ? ToResponse(post)
            : BlogErrors.NotFound(slug);

    public async Task<Result<BlogPostResponse>> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        await posts.GetByIdAsync(id, cancellationToken) is { } post
            ? ToResponse(post)
            : BlogErrors.NotFound(id.ToString());

    public async Task<Result<BlogPostResponse>> CreateAsync(SaveBlogPostRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var input = BlogPostInput.Validate(request);
        if (!input.IsSuccess)
        {
            return input.Error;
        }

        var valid = input.Value;
        if (await posts.SlugExistsAsync(valid.Slug, cancellationToken))
        {
            return BlogErrors.SlugTaken(valid.Slug);
        }

        var now = timeProvider.GetUtcNow();
        var post = BlogPost.Create(valid.Title, valid.Slug, valid.Summary, valid.Content, valid.Category, now);
        post.SetPinned(request.IsPinned);
        if (request.IsPublished)
        {
            post.Publish(now);
        }

        posts.Add(post);
        await audit.RecordAsync(AuditActions.BlogPostCreated, valid.Slug.Value,
            $"{valid.Title} ({(post.IsPublished ? "published" : "draft")})", cancellationToken);

        return await SaveAsync(post, valid.Slug, cancellationToken);
    }

    public async Task<Result<BlogPostResponse>> UpdateAsync(Guid id, SaveBlogPostRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var post = await posts.GetByIdAsync(id, cancellationToken);
        if (post is null)
        {
            return BlogErrors.NotFound(id.ToString());
        }

        var input = BlogPostInput.Validate(request);
        if (!input.IsSuccess)
        {
            return input.Error;
        }

        var valid = input.Value;
        if (valid.Slug != post.Slug && await posts.SlugExistsAsync(valid.Slug, cancellationToken))
        {
            return BlogErrors.SlugTaken(valid.Slug);
        }

        var previousSlug = post.Slug;
        var wasPublished = post.IsPublished;
        var now = timeProvider.GetUtcNow();
        post.UpdateDetails(valid.Title, valid.Slug, valid.Summary, valid.Content, valid.Category, now);
        post.SetPinned(request.IsPinned);
        if (request.IsPublished)
        {
            post.Publish(now);
        }
        else
        {
            post.Unpublish(now);
        }

        var details = previousSlug == valid.Slug ? valid.Title : $"{valid.Title} (renamed from {previousSlug.Value})";
        await audit.RecordAsync(AuditActions.BlogPostUpdated, valid.Slug.Value, details, cancellationToken);
        if (wasPublished != post.IsPublished)
        {
            await audit.RecordAsync(post.IsPublished ? AuditActions.BlogPostPublished : AuditActions.BlogPostUnpublished,
                valid.Slug.Value, valid.Title, cancellationToken);
        }

        return await SaveAsync(post, valid.Slug, cancellationToken);
    }

    public Task<Result> SetPinnedAsync(Guid id, bool pinned, CancellationToken cancellationToken = default) =>
        ChangeAsync(id, post => post.IsPinned == pinned ? null : pinned ? AuditActions.BlogPostPinned : AuditActions.BlogPostUnpinned,
            (post, _) => post.SetPinned(pinned), cancellationToken);

    public Task<Result> SetPublishedAsync(Guid id, bool published, CancellationToken cancellationToken = default) =>
        ChangeAsync(id, post => post.IsPublished == published ? null : published ? AuditActions.BlogPostPublished : AuditActions.BlogPostUnpublished,
            (post, now) =>
            {
                if (published)
                {
                    post.Publish(now);
                }
                else
                {
                    post.Unpublish(now);
                }
            },
            cancellationToken);

    public async Task<Result> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var post = await posts.GetByIdAsync(id, cancellationToken);
        if (post is null)
        {
            return BlogErrors.NotFound(id.ToString());
        }

        posts.Remove(post);
        await audit.RecordAsync(AuditActions.BlogPostDeleted, post.Slug.Value, post.Title, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    /// <summary>Applies a one-field change; one that changes nothing is a success without a save or an audit entry.</summary>
    private async Task<Result> ChangeAsync(
        Guid id,
        Func<BlogPost, string?> auditAction,
        Action<BlogPost, DateTimeOffset> change,
        CancellationToken cancellationToken)
    {
        var post = await posts.GetByIdAsync(id, cancellationToken);
        if (post is null)
        {
            return BlogErrors.NotFound(id.ToString());
        }

        if (auditAction(post) is not { } action)
        {
            return Result.Success();
        }

        change(post, timeProvider.GetUtcNow());
        await audit.RecordAsync(action, post.Slug.Value, post.Title, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    private async Task<Result<BlogPostResponse>> SaveAsync(BlogPost post, Slug slug, CancellationToken cancellationToken)
    {
        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (UniqueConstraintViolationException)
        {
            // Another request claimed the slug between our check and this save.
            return BlogErrors.SlugTaken(slug);
        }

        return ToResponse(post);
    }

    /// <summary>
    /// Posts whose categories differ only in case or punctuation ("cooking", "Cooking") share a
    /// category slug. They're all shown with the label of the most recently edited one, so fixing
    /// the label on one post fixes it everywhere.
    /// </summary>
    private static List<BlogPostSummaryResponse> ToResponses(IReadOnlyList<BlogPostSummary> summaries)
    {
        var labels = summaries
            .GroupBy(summary => summary.CategorySlug)
            .ToDictionary(group => group.Key, group => group.MaxBy(summary => summary.UpdatedAtUtc)!.Category);

        return summaries
            .Select(summary => new BlogPostSummaryResponse(
                summary.Id,
                summary.Title,
                summary.Slug.Value,
                summary.Summary,
                labels[summary.CategorySlug],
                summary.CategorySlug.Value,
                summary.IsPinned,
                summary.PublishedAtUtc,
                summary.ReadingMinutes,
                summary.UpdatedAtUtc))
            .ToList();
    }

    private static BlogPostResponse ToResponse(BlogPost post) => new(
        post.Id,
        post.Title,
        post.Slug.Value,
        post.Summary,
        post.Content,
        post.Category,
        post.CategorySlug.Value,
        post.IsPinned,
        post.PublishedAtUtc,
        post.ReadingMinutes,
        post.CreatedAtUtc,
        post.UpdatedAtUtc);
}

/// <summary>Builds the category filter for a list of posts.</summary>
public static class BlogCategories
{
    /// <summary>Each category once, most used first, then by name.</summary>
    public static IReadOnlyList<BlogCategoryResponse> From(IEnumerable<BlogPostSummaryResponse> posts) =>
        posts
            .GroupBy(post => post.CategorySlug, StringComparer.Ordinal)
            .Select(group => new BlogCategoryResponse(group.First().Category, group.Key, group.Count()))
            .OrderByDescending(category => category.PostCount)
            .ThenBy(category => category.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
}

internal static class BlogErrors
{
    public static Error NotFound(string idOrSlug) =>
        Error.NotFound("blog.not_found", $"Blog post '{idOrSlug}' was not found.");

    public static Error SlugTaken(Slug slug) =>
        Error.Conflict("blog.slug_taken", $"A blog post with slug '{slug}' already exists.");
}
