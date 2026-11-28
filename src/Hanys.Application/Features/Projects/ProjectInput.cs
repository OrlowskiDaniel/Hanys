using Hanys.Application.Common;
using Hanys.Domain.Entities;
using Hanys.Domain.ValueObjects;

namespace Hanys.Application.Features.Projects;

/// <summary>Request values that passed validation and were converted to domain types.</summary>
internal sealed record ProjectInput(string Name, Slug Slug, string Summary, Uri? RepositoryUrl, int DisplayOrder)
{
    /// <summary>Validates every field and reports all problems at once, keyed by request property.</summary>
    public static Result<ProjectInput> Validate(
        string? name,
        string? slug,
        string? summary,
        string? repositoryUrl,
        int displayOrder)
    {
        var errors = new ValidationErrors();

        errors.RequiredText("name", name, Project.NameMaxLength, "Name");
        var parsedSlug = errors.Capture("slug", () => Slug.Create(slug));
        errors.RequiredText("summary", summary, Project.SummaryMaxLength, "Summary");
        var parsedUrl = ParseRepositoryUrl(repositoryUrl, errors);

        if (displayOrder < 0)
        {
            errors.Add("displayOrder", "Display order cannot be negative.");
        }

        return errors.HasErrors
            ? errors.ToError()
            : new ProjectInput(name!, parsedSlug!, summary!, parsedUrl, displayOrder);
    }

    private static Uri? ParseRepositoryUrl(string? value, ValidationErrors errors)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var url)
            || (url.Scheme != Uri.UriSchemeHttps && url.Scheme != Uri.UriSchemeHttp))
        {
            errors.Add("repositoryUrl", "Repository URL must be an absolute http or https URL.");
            return null;
        }

        if (url.AbsoluteUri.Length > Project.RepositoryUrlMaxLength)
        {
            errors.Add("repositoryUrl", $"Repository URL must be at most {Project.RepositoryUrlMaxLength} characters.");
            return null;
        }

        return url;
    }
}
