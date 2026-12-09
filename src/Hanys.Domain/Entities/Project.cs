using Hanys.Domain.Common;
using Hanys.Domain.ValueObjects;

namespace Hanys.Domain.Entities;

/// <summary>A portfolio project shown on the Projects page.</summary>
public sealed class Project
{
    public const int NameMaxLength = 120;
    public const int SummaryMaxLength = 1000;
    public const int RepositoryUrlMaxLength = 500;

    private Project()
    {
        // Required by EF Core.
    }

    public Guid Id { get; private set; }

    public string Name { get; private set; } = null!;

    public Slug Slug { get; private set; } = null!;

    public string Summary { get; private set; } = null!;

    public Uri? RepositoryUrl { get; private set; }

    /// <summary>Lower values are shown first.</summary>
    public int DisplayOrder { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset UpdatedAtUtc { get; private set; }

    public static Project Create(
        string name,
        Slug slug,
        string summary,
        Uri? repositoryUrl,
        int displayOrder,
        DateTimeOffset nowUtc)
    {
        var now = Guard.Utc(nowUtc, nameof(nowUtc));
        var project = new Project
        {
            Id = Guid.CreateVersion7(now),
            CreatedAtUtc = now
        };

        project.UpdateDetails(name, slug, summary, repositoryUrl, displayOrder, now);
        return project;
    }

    public void UpdateDetails(
        string name,
        Slug slug,
        string summary,
        Uri? repositoryUrl,
        int displayOrder,
        DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(slug);

        if (displayOrder < 0)
        {
            throw new DomainValidationException("Display order cannot be negative.");
        }

        var now = Guard.Utc(nowUtc, nameof(nowUtc));
        if (now < CreatedAtUtc)
        {
            throw new DomainValidationException("A project cannot be updated before it was created.");
        }

        Name = Guard.RequiredText(name, NameMaxLength, "Project name");
        Slug = slug;
        Summary = Guard.RequiredText(summary, SummaryMaxLength, "Project summary");
        RepositoryUrl = Guard.OptionalHttpUrl(repositoryUrl, RepositoryUrlMaxLength, "Repository URL");
        DisplayOrder = displayOrder;
        UpdatedAtUtc = now;
    }
}
