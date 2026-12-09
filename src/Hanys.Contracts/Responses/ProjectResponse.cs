namespace Hanys.Contracts.Responses;

public sealed record ProjectResponse(
    Guid Id,
    string Name,
    string Slug,
    string Summary,
    string? RepositoryUrl,
    int DisplayOrder,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc);
