using Hanys.Application.Common;
using Hanys.Contracts.Responses;
using Microsoft.Extensions.Options;

namespace Hanys.Application.Features.Resume;

public interface IResumeQueries
{
    /// <returns>The résumé, or not found when none is configured.</returns>
    Result<ResumeResponse> Get();
}

internal sealed class ResumeQueries(IOptionsMonitor<ResumeOptions> options) : IResumeQueries
{
    public Result<ResumeResponse> Get()
    {
        var resume = options.CurrentValue;
        if (!resume.IsConfigured)
        {
            return Error.NotFound("resume.not_found", "No résumé has been published.");
        }

        return new ResumeResponse(
            resume.Name!.Trim(),
            resume.Headline!.Trim(),
            Optional(resume.Email),
            Optional(resume.Location),
            Optional(resume.Summary),
            resume.Links.Select(link => new ResumeLinkResponse(link.Label!.Trim(), new Uri(link.Url!).AbsoluteUri)).ToList(),
            resume.Skills
                .Select(group => new ResumeSkillGroupResponse(group.Category!.Trim(), Clean(group.Items)))
                .ToList(),
            resume.Experience
                .Select(entry => new ResumeExperienceResponse(
                    entry.Title!.Trim(),
                    entry.Organization!.Trim(),
                    Optional(entry.Location),
                    entry.Start!.Value,
                    entry.End,
                    Optional(entry.Summary),
                    Clean(entry.Highlights)))
                .ToList(),
            resume.Education
                .Select(entry => new ResumeEducationResponse(
                    entry.Institution!.Trim(),
                    entry.Qualification!.Trim(),
                    entry.StartYear,
                    entry.EndYear,
                    entry.Completed,
                    Optional(entry.Summary)))
                .ToList(),
            resume.Languages
                .Select(language => new ResumeLanguageResponse(language.Name!.Trim(), Optional(language.Level)))
                .ToList());
    }

    private static string? Optional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static List<string> Clean(IEnumerable<string> items) =>
        items.Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).ToList();
}
