using Hanys.Application.Interfaces.Persistence;
using Hanys.Domain.Entities;
using Hanys.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;

namespace Hanys.Infrastructure.Persistence.Repositories;

internal sealed class BlogPostRepository(ApplicationDbContext dbContext) : IBlogPostRepository
{
    public Task<BlogPost?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        dbContext.BlogPosts.SingleOrDefaultAsync(post => post.Id == id, cancellationToken);

    public Task<BlogPost?> GetBySlugAsync(Slug slug, CancellationToken cancellationToken = default) =>
        dbContext.BlogPosts.AsNoTracking().SingleOrDefaultAsync(post => post.Slug == slug, cancellationToken);

    public async Task<IReadOnlyList<BlogPostSummary>> ListSummariesAsync(bool publishedOnly, CancellationToken cancellationToken = default)
    {
        var query = dbContext.BlogPosts.AsNoTracking();
        if (publishedOnly)
        {
            query = query.Where(post => post.PublishedAtUtc != null);
        }

        // PostgreSQL sorts NULLs first in descending order, so drafts lead each group.
        return await query
            .OrderByDescending(post => post.IsPinned)
            .ThenByDescending(post => post.PublishedAtUtc)
            .ThenByDescending(post => post.UpdatedAtUtc)
            .Select(post => new BlogPostSummary(
                post.Id,
                post.Title,
                post.Slug,
                post.Summary,
                post.Category,
                post.CategorySlug,
                post.IsPinned,
                post.PublishedAtUtc,
                post.ReadingMinutes,
                post.UpdatedAtUtc))
            .ToListAsync(cancellationToken);
    }

    public Task<bool> SlugExistsAsync(Slug slug, CancellationToken cancellationToken = default) =>
        dbContext.BlogPosts.AnyAsync(post => post.Slug == slug, cancellationToken);

    public void Add(BlogPost post) => dbContext.BlogPosts.Add(post);

    public void Remove(BlogPost post) => dbContext.BlogPosts.Remove(post);
}
