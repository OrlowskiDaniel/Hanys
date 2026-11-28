namespace Hanys.Contracts.Requests;

/// <summary>Replaces every editable field of a project.</summary>
/// <inheritdoc cref="CreateProjectRequest"/>
public sealed record UpdateProjectRequest(
    string? Name,
    string? Slug,
    string? Summary,
    string? RepositoryUrl,
    int DisplayOrder);
