using Hanys.Application.Common;
using Hanys.Contracts.Requests;
using Hanys.Domain.Common;
using Hanys.Domain.Entities;
using Hanys.Domain.ValueObjects;

namespace Hanys.Application.Features.Blog;

/// <summary>Request values that passed validation and were converted to domain types.</summary>
internal sealed record BlogPostInput(string Title, Slug Slug, string Summary, string Content, string Category)
{
    /// <summary>
    /// Validates every field and reports all problems at once, keyed by request property. A blank
    /// slug is derived from the title.
    /// </summary>
    public static Result<BlogPostInput> Validate(SaveBlogPostRequest request)
    {
        var errors = new ValidationErrors();

        errors.RequiredText("title", request.Title, BlogPost.TitleMaxLength, "Title");
        var slug = ParseSlug(request, errors);
        errors.RequiredText("summary", request.Summary, BlogPost.SummaryMaxLength, "Summary");
        errors.RequiredText("content", request.Content, BlogPost.ContentMaxLength, "Content");
        var category = ParseCategory(request.Category, errors);

        return errors.HasErrors
            ? errors.ToError()
            : new BlogPostInput(request.Title!, slug!, request.Summary!, request.Content!, category!);
    }

    private static Slug? ParseSlug(SaveBlogPostRequest request, ValidationErrors errors)
    {
        if (!string.IsNullOrWhiteSpace(request.Slug))
        {
            return errors.Capture("slug", () => Slug.Create(request.Slug));
        }

        if (string.IsNullOrWhiteSpace(request.Title))
        {
            // The title is reported missing already; there is nothing to derive a slug from.
            return null;
        }

        if (Slug.TryCreateFromTitle(request.Title, out var derived))
        {
            return derived;
        }

        errors.Add("slug", "The title has no letters or digits to build a slug from. Enter a slug.");
        return null;
    }

    private static string? ParseCategory(string? category, ValidationErrors errors)
    {
        try
        {
            return BlogPost.NormalizeCategory(category).Name;
        }
        catch (DomainValidationException exception)
        {
            errors.Add("category", exception.Message);
            return null;
        }
    }
}
