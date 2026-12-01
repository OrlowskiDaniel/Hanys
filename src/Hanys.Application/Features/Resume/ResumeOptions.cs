using System.Net.Mail;

namespace Hanys.Application.Features.Resume;

/// <summary>
/// The résumé served by the public API. It's content, not data the app produces, so it lives in
/// configuration (<c>resume.json</c> next to the app) and is re-read when that file changes.
/// Leave <see cref="Name"/> empty to not publish a résumé.
/// </summary>
public sealed class ResumeOptions
{
    public const string SectionName = "Resume";

    public string? Name { get; set; }

    public string? Headline { get; set; }

    /// <summary>Public contact address. Optional; leave phone numbers and home addresses out.</summary>
    public string? Email { get; set; }

    public string? Location { get; set; }

    public string? Summary { get; set; }

    public List<ResumeLink> Links { get; set; } = [];

    public List<ResumeSkillGroup> Skills { get; set; } = [];

    public List<ResumeExperience> Experience { get; set; } = [];

    public List<ResumeLanguage> Languages { get; set; } = [];

    public List<ResumeEducation> Education { get; set; } = [];

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Name);

    public IEnumerable<string> Validate()
    {
        if (!IsConfigured)
        {
            yield break;
        }

        if (string.IsNullOrWhiteSpace(Headline))
        {
            yield return $"{SectionName}:{nameof(Headline)} is required when {SectionName}:{nameof(Name)} is set.";
        }

        if (!string.IsNullOrWhiteSpace(Email) && !IsEmail(Email))
        {
            yield return $"{SectionName}:{nameof(Email)} is not a valid email address.";
        }

        for (var i = 0; i < Links.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(Links[i].Label))
            {
                yield return $"{SectionName}:{nameof(Links)}:{i}:{nameof(ResumeLink.Label)} is required.";
            }

            if (!Uri.TryCreate(Links[i].Url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            {
                yield return $"{SectionName}:{nameof(Links)}:{i}:{nameof(ResumeLink.Url)} must be an absolute http or https URL.";
            }
        }

        for (var i = 0; i < Skills.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(Skills[i].Category))
            {
                yield return $"{SectionName}:{nameof(Skills)}:{i}:{nameof(ResumeSkillGroup.Category)} is required.";
            }
        }

        for (var i = 0; i < Experience.Count; i++)
        {
            var entry = Experience[i];
            var prefix = $"{SectionName}:{nameof(Experience)}:{i}";
            if (string.IsNullOrWhiteSpace(entry.Title) || string.IsNullOrWhiteSpace(entry.Organization))
            {
                yield return $"{prefix} needs a {nameof(ResumeExperience.Title)} and an {nameof(ResumeExperience.Organization)}.";
            }

            if (entry.Start is null)
            {
                yield return $"{prefix}:{nameof(ResumeExperience.Start)} is required.";
            }
            else if (entry.End < entry.Start)
            {
                yield return $"{prefix}:{nameof(ResumeExperience.End)} cannot be before {nameof(ResumeExperience.Start)}.";
            }
        }

        for (var i = 0; i < Languages.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(Languages[i].Name))
            {
                yield return $"{SectionName}:{nameof(Languages)}:{i}:{nameof(ResumeLanguage.Name)} is required.";
            }
        }

        for (var i = 0; i < Education.Count; i++)
        {
            var entry = Education[i];
            var prefix = $"{SectionName}:{nameof(Education)}:{i}";
            if (string.IsNullOrWhiteSpace(entry.Institution) || string.IsNullOrWhiteSpace(entry.Qualification))
            {
                yield return $"{prefix} needs an {nameof(ResumeEducation.Institution)} and a {nameof(ResumeEducation.Qualification)}.";
            }

            if (entry.EndYear < entry.StartYear)
            {
                yield return $"{prefix}:{nameof(ResumeEducation.EndYear)} cannot be before {nameof(ResumeEducation.StartYear)}.";
            }
        }
    }

    private static bool IsEmail(string value) =>
        MailAddress.TryCreate(value.Trim(), out var address) && address.Address == value.Trim();
}

public sealed class ResumeLink
{
    public string? Label { get; set; }

    public string? Url { get; set; }
}

public sealed class ResumeSkillGroup
{
    public string? Category { get; set; }

    public List<string> Items { get; set; } = [];
}

/// <summary>
/// Dates are ISO dates; use the first of the month (<c>2025-08-01</c>) when only the month matters.
/// Leave <see cref="End"/> out for a current role.
/// </summary>
public sealed class ResumeExperience
{
    public string? Title { get; set; }

    public string? Organization { get; set; }

    public string? Location { get; set; }

    public DateOnly? Start { get; set; }

    public DateOnly? End { get; set; }

    public string? Summary { get; set; }

    public List<string> Highlights { get; set; } = [];
}

/// <summary>A spoken language, e.g. <c>English</c> at <c>B2</c>.</summary>
public sealed class ResumeLanguage
{
    public string? Name { get; set; }

    public string? Level { get; set; }
}

/// <summary>Years only, as on most CVs. For ongoing study, <see cref="EndYear"/> is the expected year.</summary>
public sealed class ResumeEducation
{
    public string? Institution { get; set; }

    public string? Qualification { get; set; }

    public int? StartYear { get; set; }

    public int? EndYear { get; set; }

    /// <summary>False while still studying.</summary>
    public bool Completed { get; set; }

    public string? Summary { get; set; }
}
