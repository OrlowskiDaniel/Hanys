using Hanys.Domain.Entities;
using Hanys.Domain.ValueObjects;

namespace Hanys.Application.Interfaces.Persistence;

public interface IBlogPostRepository
{
    /// <summary>Returns a tracked post for updates, or <see langword="null"/>.</summary>
    Task<BlogPost?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Returns a read-only post, published or not, or <see langword="null"/>.</summary>
    Task<BlogPost?> GetBySlugAsync(Slug slug, CancellationToken cancellationToken = default);

    /// <summary>
    /// Every post without its body, pinned first, then newest published first. Drafts, which
    /// have no publish date, come before published posts and are ordered by last update.
    /// </summary>
    Task<IReadOnlyList<BlogPostSummary>> ListSummariesAsync(bool publishedOnly, CancellationToken cancellationToken = default);

    Task<bool> SlugExistsAsync(Slug slug, CancellationToken cancellationToken = default);

    void Add(BlogPost post);

    void Remove(BlogPost post);
}

/// <summary>A post as listed: everything but the body, which can be long.</summary>
public sealed record BlogPostSummary(
    Guid Id,
    string Title,
    Slug Slug,
    string Summary,
    string Category,
    Slug CategorySlug,
    bool IsPinned,
    DateTimeOffset? PublishedAtUtc,
    int ReadingMinutes,
    DateTimeOffset UpdatedAtUtc);
