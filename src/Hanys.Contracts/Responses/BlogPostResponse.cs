namespace Hanys.Contracts.Responses;

/// <summary>A blog post as listed: everything but the body.</summary>
public sealed record BlogPostSummaryResponse(
    Guid Id,
    string Title,
    string Slug,
    string Summary,
    string Category,
    string CategorySlug,
    bool IsPinned,
    DateTimeOffset? PublishedAtUtc,
    int ReadingMinutes,
    DateTimeOffset UpdatedAtUtc)
{
    public bool IsPublished => PublishedAtUtc is not null;
}

/// <summary>A blog post with its Markdown body.</summary>
public sealed record BlogPostResponse(
    Guid Id,
    string Title,
    string Slug,
    string Summary,
    string Content,
    string Category,
    string CategorySlug,
    bool IsPinned,
    DateTimeOffset? PublishedAtUtc,
    int ReadingMinutes,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc)
{
    public bool IsPublished => PublishedAtUtc is not null;
}

/// <summary>A category and how many posts use it.</summary>
public sealed record BlogCategoryResponse(string Name, string Slug, int PostCount);
