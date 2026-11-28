namespace Hanys.Contracts.Requests;

/// <param name="Slug">Lowercase letters, digits and single hyphens, e.g. <c>hanys</c>.</param>
/// <param name="RepositoryUrl">Optional absolute http or https URL.</param>
/// <param name="DisplayOrder">Lower values are shown first. Must not be negative.</param>
public sealed record CreateProjectRequest(
    string? Name,
    string? Slug,
    string? Summary,
    string? RepositoryUrl,
    int DisplayOrder);
