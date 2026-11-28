namespace Hanys.Domain.Entities;

/// <summary>A portfolio project shown on the Projects page.</summary>
public sealed class Project
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required string Name { get; set; }

    /// <summary>URL-friendly unique identifier.</summary>
    public required string Slug { get; set; }

    public required string Summary { get; set; }

    public string? RepositoryUrl { get; set; }

    public int DisplayOrder { get; set; }

    public DateTimeOffset CreatedAtUtc { get; init; }

    public DateTimeOffset UpdatedAtUtc { get; set; }
}
