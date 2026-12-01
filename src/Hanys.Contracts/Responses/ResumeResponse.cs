namespace Hanys.Contracts.Responses;

/// <summary>A résumé, as configured by the site owner. Lists keep their configured order.</summary>
public sealed record ResumeResponse(
    string Name,
    string Headline,
    string? Email,
    string? Location,
    string? Summary,
    IReadOnlyList<ResumeLinkResponse> Links,
    IReadOnlyList<ResumeSkillGroupResponse> Skills,
    IReadOnlyList<ResumeExperienceResponse> Experience,
    IReadOnlyList<ResumeEducationResponse> Education,
    IReadOnlyList<ResumeLanguageResponse> Languages);

/// <param name="Url">An absolute http or https URL.</param>
public sealed record ResumeLinkResponse(string Label, string Url);

public sealed record ResumeSkillGroupResponse(string Category, IReadOnlyList<string> Items);

/// <param name="Start">Month precision: the day is always 1.</param>
/// <param name="End">Null for a current role.</param>
public sealed record ResumeExperienceResponse(
    string Title,
    string Organization,
    string? Location,
    DateOnly Start,
    DateOnly? End,
    string? Summary,
    IReadOnlyList<string> Highlights);

/// <param name="EndYear">For ongoing study (<paramref name="IsCompleted"/> false), the expected year.</param>
public sealed record ResumeEducationResponse(
    string Institution,
    string Qualification,
    int? StartYear,
    int? EndYear,
    bool IsCompleted,
    string? Summary);

/// <param name="Level">E.g. <c>Native</c>, <c>Fluent</c> or a CEFR level such as <c>B1</c>.</param>
public sealed record ResumeLanguageResponse(string Name, string? Level);
