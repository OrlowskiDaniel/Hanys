using System.Text.RegularExpressions;
using Hanys.Domain.Common;
using Hanys.Domain.ValueObjects;

namespace Hanys.Domain.Entities;

/// <summary>
/// A blog post written in Markdown. Drafts are visible only in the admin area; a published post
/// is public. Pinned posts are listed before all others.
/// </summary>
public sealed partial class BlogPost
{
    public const int TitleMaxLength = 160;
    public const int SummaryMaxLength = 400;
    /// <summary>About 8,000 words. The admin editor sends the whole body over the Blazor circuit, whose message limit is sized for this.</summary>
    public const int ContentMaxLength = 50_000;
    public const int CategoryMaxLength = 40;

    /// <summary>Average silent reading speed used for the reading-time estimate.</summary>
    public const int WordsPerMinute = 220;

    private BlogPost()
    {
        // Required by EF Core.
    }

    public Guid Id { get; private set; }

    public string Title { get; private set; } = null!;

    public Slug Slug { get; private set; } = null!;

    /// <summary>A short teaser shown on the post list.</summary>
    public string Summary { get; private set; } = null!;

    /// <summary>The body, in Markdown.</summary>
    public string Content { get; private set; } = null!;

    /// <summary>The label shown to readers, such as "Cooking".</summary>
    public string Category { get; private set; } = null!;

    /// <summary>The category's URL form, such as <c>cooking</c>; posts are filtered by it.</summary>
    public Slug CategorySlug { get; private set; } = null!;

    public bool IsPinned { get; private set; }

    /// <summary>When the post went public; <see langword="null"/> while it is a draft.</summary>
    public DateTimeOffset? PublishedAtUtc { get; private set; }

    public bool IsPublished => PublishedAtUtc is not null;

    /// <summary>Estimated minutes to read the content; at least 1.</summary>
    public int ReadingMinutes { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset UpdatedAtUtc { get; private set; }

    public static BlogPost Create(
        string title,
        Slug slug,
        string summary,
        string content,
        string category,
        DateTimeOffset nowUtc)
    {
        var now = Guard.Utc(nowUtc, nameof(nowUtc));
        var post = new BlogPost
        {
            Id = Guid.CreateVersion7(now),
            CreatedAtUtc = now
        };

        post.UpdateDetails(title, slug, summary, content, category, now);
        return post;
    }

    public void UpdateDetails(
        string title,
        Slug slug,
        string summary,
        string content,
        string category,
        DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(slug);

        var now = Touch(nowUtc);
        Title = Guard.RequiredText(title, TitleMaxLength, "Title");
        Slug = slug;
        Summary = Guard.RequiredText(summary, SummaryMaxLength, "Summary");
        Content = Guard.RequiredText(content, ContentMaxLength, "Content");
        (Category, CategorySlug) = NormalizeCategory(category);
        ReadingMinutes = EstimateReadingMinutes(Content);
        UpdatedAtUtc = now;
    }

    /// <summary>Makes the post public. Publishing a published post keeps its original date.</summary>
    public void Publish(DateTimeOffset nowUtc)
    {
        var now = Touch(nowUtc);
        if (PublishedAtUtc is null)
        {
            PublishedAtUtc = now;
            UpdatedAtUtc = now;
        }
    }

    /// <summary>Turns the post back into a draft.</summary>
    public void Unpublish(DateTimeOffset nowUtc)
    {
        var now = Touch(nowUtc);
        if (PublishedAtUtc is not null)
        {
            PublishedAtUtc = null;
            UpdatedAtUtc = now;
        }
    }

    /// <summary>
    /// Pins or unpins the post. Pinning is about where the post is listed, not what it says, so
    /// <see cref="UpdatedAtUtc"/> is left alone; readers aren't told a post was "updated".
    /// </summary>
    public void SetPinned(bool pinned) => IsPinned = pinned;

    /// <summary>
    /// Trims the label and collapses inner whitespace ("  Home   Lab " becomes "Home Lab"), and
    /// derives its slug. A label with no letters or digits is rejected, since it couldn't be filtered.
    /// </summary>
    /// <exception cref="DomainValidationException">The category is missing, too long or unusable.</exception>
    public static (string Name, Slug Slug) NormalizeCategory(string? category)
    {
        var name = Whitespace().Replace(Guard.RequiredText(category, CategoryMaxLength, "Category"), " ");
        return Slug.TryCreateFromTitle(name, out var slug)
            ? (name, slug)
            : throw new DomainValidationException("Category must contain at least one letter or digit.");
    }

    public static int EstimateReadingMinutes(string? content)
    {
        var words = string.IsNullOrWhiteSpace(content) ? 0 : Words().Count(content);
        return Math.Max(1, (int)Math.Ceiling(words / (double)WordsPerMinute));
    }

    private DateTimeOffset Touch(DateTimeOffset nowUtc)
    {
        var now = Guard.Utc(nowUtc, nameof(nowUtc));
        return now < CreatedAtUtc
            ? throw new DomainValidationException("A blog post cannot be changed before it was created.")
            : now;
    }

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"\S+", RegexOptions.CultureInvariant)]
    private static partial Regex Words();
}
