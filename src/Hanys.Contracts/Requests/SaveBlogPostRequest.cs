namespace Hanys.Contracts.Requests;

/// <summary>Creates or updates a blog post.</summary>
/// <param name="Slug">Lowercase letters, digits and single hyphens. Leave blank to derive it from the title.</param>
/// <param name="Content">The body, in Markdown.</param>
/// <param name="Category">A free-form label such as <c>Programming</c> or <c>Cooking</c>.</param>
/// <param name="IsPinned">Pinned posts are listed before all others.</param>
/// <param name="IsPublished">Published posts are public; the rest are drafts.</param>
public sealed record SaveBlogPostRequest(
    string? Title,
    string? Slug,
    string? Summary,
    string? Content,
    string? Category,
    bool IsPinned,
    bool IsPublished);
