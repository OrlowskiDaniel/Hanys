using System.Globalization;

namespace Hanys.Web.Components.Blog;

internal static class BlogFormat
{
    /// <summary>The number of category colors defined in app.css (<c>.tone-0</c> and up).</summary>
    public const int ToneCount = 6;

    /// <summary>
    /// A stable color for a category, so "Cooking" looks the same on every page and every
    /// visit. (<see cref="string.GetHashCode()"/> changes between runs, so it can't be used.)
    /// </summary>
    public static string Tone(string categorySlug)
    {
        var hash = 0u;
        foreach (var character in categorySlug)
        {
            hash = unchecked((hash * 31) + character);
        }

        return $"tone-{hash % ToneCount}";
    }

    /// <summary>"Dec 10, 2026".</summary>
    public static string Date(DateTimeOffset? value) =>
        value is { } at ? at.UtcDateTime.ToString("MMM d, yyyy", CultureInfo.InvariantCulture) : "Draft";

    public static string ReadingTime(int minutes) => $"{minutes} min read";

    public static string PostUrl(string slug) => $"/blog/{Uri.EscapeDataString(slug)}";

    public static string CategoryUrl(string? categorySlug) =>
        categorySlug is null ? "/blog" : $"/blog?category={Uri.EscapeDataString(categorySlug)}";
}
