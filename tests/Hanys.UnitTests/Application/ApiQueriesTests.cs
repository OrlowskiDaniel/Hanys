using Hanys.Application.Common;
using Hanys.Application.Features.Resume;
using Hanys.Application.Features.SiteStatus;
using Microsoft.Extensions.Options;

namespace Hanys.UnitTests.Application;

public sealed class ResumeTests
{
    private static ResumeOptions Valid() => new()
    {
        Name = "  Test Person ",
        Headline = "Developer",
        Email = " test@example.com ",
        Links = [new() { Label = "GitHub", Url = "https://github.com/example" }],
        Skills = [new() { Category = "Application", Items = ["C#", " ", " Blazor "] }],
        Experience = [new() { Title = "Engineer", Organization = "Example", Start = new DateOnly(2024, 9, 1) }],
        Education = [new() { Institution = "University", Qualification = "BSc", StartYear = 2024, EndYear = 2028 }],
        Languages = [new() { Name = "Polish", Level = "Fluent" }, new() { Name = " Dutch " }],
    };

    private static Result<Hanys.Contracts.Responses.ResumeResponse> Get(ResumeOptions options) =>
        new ResumeQueries(new StaticOptionsMonitor<ResumeOptions>(options)).Get();

    [Fact]
    public void A_complete_resume_is_valid() => Assert.Empty(Valid().Validate());

    [Fact]
    public void An_empty_resume_is_valid_and_not_published()
    {
        var options = new ResumeOptions();

        Assert.Empty(options.Validate());
        Assert.Equal("resume.not_found", Get(options).Error?.Code);
        Assert.Equal(ErrorType.NotFound, Get(options).Error?.Type);
    }

    [Fact]
    public void Every_problem_is_reported()
    {
        var options = Valid();
        options.Headline = null;
        options.Email = "not an email";
        options.Languages.Add(new() { Level = "B1" });
        options.Links.Add(new() { Label = "Mail", Url = "mailto:someone@example.com" });
        options.Experience.Add(new() { Title = "Intern", Organization = "Example", Start = new DateOnly(2024, 1, 1), End = new DateOnly(2023, 1, 1) });
        options.Education.Add(new() { Qualification = "BSc", StartYear = 2022, EndYear = 2020 });

        var errors = options.Validate().ToList();

        Assert.Equal(7, errors.Count);
        Assert.Contains(errors, error => error.StartsWith("Resume:Email", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.StartsWith("Resume:Languages:2:Name", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.StartsWith("Resume:Education:1:EndYear", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.StartsWith("Resume:Headline", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.StartsWith("Resume:Links:1:Url", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.StartsWith("Resume:Experience:1:End", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.StartsWith("Resume:Education:1", StringComparison.Ordinal));
    }

    [Fact]
    public void The_response_is_trimmed_and_keeps_configured_order()
    {
        var resume = Get(Valid()).Value;

        Assert.Equal("Test Person", resume.Name);
        Assert.Equal(["C#", "Blazor"], resume.Skills[0].Items);
        Assert.Null(resume.Experience[0].End);
        Assert.Null(resume.Location);
        Assert.Equal("test@example.com", resume.Email);
        Assert.Equal(("Dutch", (string?)null), (resume.Languages[1].Name, resume.Languages[1].Level));
        Assert.Equal((2024, 2028, false), (resume.Education[0].StartYear, resume.Education[0].EndYear, resume.Education[0].IsCompleted));
    }

    private sealed class StaticOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;

        public T Get(string? name) => value;

        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}

public sealed class PublicStatusRollupTests
{
    [Theory]
    [InlineData("Healthy", "Healthy", true, "Healthy")]
    [InlineData("Starting", "Healthy", true, "Starting")]
    [InlineData("Healthy", "Unknown", false, "Starting")]
    [InlineData("Degraded", "Healthy", true, "Degraded")]
    [InlineData("Healthy", "Unavailable", true, "Degraded")]
    [InlineData("Unavailable", "Healthy", true, "Degraded")]
    public void Overall_status(string monitoring, string services, bool topologyLoaded, string expected) =>
        Assert.Equal(expected, PublicStatusQueries.Rollup(monitoring, services, topologyLoaded));
}
