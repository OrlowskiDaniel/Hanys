using Hanys.Application.Common;
using Hanys.Application.Features.Audit;
using Hanys.Application.Features.Projects;
using Hanys.Contracts.Requests;
using Microsoft.Extensions.Time.Testing;

namespace Hanys.UnitTests.Application;

public sealed class ProjectServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    private readonly InMemoryProjectRepository _projects = new();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly FakeTimeProvider _time = new(Now);
    private readonly InMemoryAuditLogRepository _audit = new();
    private readonly ProjectService _service;

    public ProjectServiceTests() =>
        _service = new ProjectService(_projects, _unitOfWork, new AuditTrail(_audit, new FixedActor(), _time), _time);

    private static CreateProjectRequest ValidCreate(string slug = "hanys") =>
        new("  Hanys ", slug, " A portfolio. ", "https://github.com/OrlowskiDaniel/Hanys", 1);

    [Fact]
    public async Task Create_saves_and_returns_the_normalized_project()
    {
        var result = await _service.CreateAsync(ValidCreate(" Hanys "));

        Assert.True(result.IsSuccess);
        Assert.Equal("Hanys", result.Value.Name);
        Assert.Equal("hanys", result.Value.Slug);
        Assert.Equal("A portfolio.", result.Value.Summary);
        Assert.Equal(Now, result.Value.CreatedAtUtc);
        Assert.Single(_projects.Items);
        Assert.Equal(1, _unitOfWork.SaveCount);
    }

    [Fact]
    public async Task Create_reports_every_invalid_field_at_once()
    {
        var result = await _service.CreateAsync(new CreateProjectRequest("", "Not A Slug!", null, "ftp://x", -1));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorType.Validation, result.Error.Type);
        Assert.Equal(["displayOrder", "name", "repositoryUrl", "slug", "summary"], result.Error.Fields!.Keys.Order());
        Assert.Empty(_projects.Items);
        Assert.Equal(0, _unitOfWork.SaveCount);
    }

    [Theory]
    [InlineData("not a url")]
    [InlineData("/relative/path")]
    [InlineData("mailto:me@example.com")]
    public async Task Create_rejects_invalid_repository_urls(string url)
    {
        var result = await _service.CreateAsync(ValidCreate() with { RepositoryUrl = url });

        Assert.Equal(["repositoryUrl"], result.Error!.Fields!.Keys);
    }

    [Fact]
    public async Task Create_treats_blank_repository_url_as_none()
    {
        var result = await _service.CreateAsync(ValidCreate() with { RepositoryUrl = "   " });

        Assert.Null(result.Value.RepositoryUrl);
    }

    [Fact]
    public async Task Create_rejects_overlong_name()
    {
        var result = await _service.CreateAsync(ValidCreate() with { Name = new string('x', 121) });

        Assert.Equal(["name"], result.Error!.Fields!.Keys);
    }

    [Fact]
    public async Task Create_returns_conflict_when_slug_exists()
    {
        await _service.CreateAsync(ValidCreate());

        var result = await _service.CreateAsync(ValidCreate());

        Assert.Equal("project.slug_taken", result.Error!.Code);
        Assert.Equal(ErrorType.Conflict, result.Error.Type);
    }

    [Fact]
    public async Task Create_returns_conflict_when_a_concurrent_save_takes_the_slug()
    {
        _unitOfWork.FailNextSaveWith = new UniqueConstraintViolationException("ix_projects_slug", new Exception());

        var result = await _service.CreateAsync(ValidCreate());

        Assert.Equal(ErrorType.Conflict, result.Error!.Type);
    }

    [Fact]
    public async Task Update_changes_fields_and_timestamp()
    {
        var created = (await _service.CreateAsync(ValidCreate())).Value;
        _time.Advance(TimeSpan.FromMinutes(5));

        var result = await _service.UpdateAsync(created.Id, new UpdateProjectRequest("Hanys 2", "hanys-2", "New.", null, 0));

        Assert.Equal("hanys-2", result.Value.Slug);
        Assert.Null(result.Value.RepositoryUrl);
        Assert.Equal(Now, result.Value.CreatedAtUtc);
        Assert.Equal(Now.AddMinutes(5), result.Value.UpdatedAtUtc);
    }

    [Fact]
    public async Task Update_keeping_its_own_slug_is_not_a_conflict()
    {
        var created = (await _service.CreateAsync(ValidCreate())).Value;

        var result = await _service.UpdateAsync(created.Id, new UpdateProjectRequest("Renamed", "hanys", "Same slug.", null, 0));

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public async Task Update_to_another_projects_slug_is_a_conflict()
    {
        await _service.CreateAsync(ValidCreate("taken"));
        var other = (await _service.CreateAsync(ValidCreate("mine"))).Value;

        var result = await _service.UpdateAsync(other.Id, new UpdateProjectRequest("Mine", "taken", "Summary.", null, 0));

        Assert.Equal("project.slug_taken", result.Error!.Code);
    }

    [Fact]
    public async Task Update_unknown_project_is_not_found()
    {
        var result = await _service.UpdateAsync(Guid.NewGuid(), new UpdateProjectRequest("Name", "slug", "Summary.", null, 0));

        Assert.Equal(ErrorType.NotFound, result.Error!.Type);
    }

    [Fact]
    public async Task Delete_removes_the_project()
    {
        var created = (await _service.CreateAsync(ValidCreate())).Value;

        var result = await _service.DeleteAsync(created.Id);

        Assert.True(result.IsSuccess);
        Assert.Empty(_projects.Items);
    }

    [Fact]
    public async Task Delete_unknown_project_is_not_found()
    {
        var result = await _service.DeleteAsync(Guid.NewGuid());

        Assert.Equal("project.not_found", result.Error!.Code);
    }

    [Theory]
    [InlineData("hanys")]
    [InlineData("HANYS")]
    public async Task Get_by_slug_is_case_insensitive(string slug)
    {
        await _service.CreateAsync(ValidCreate());

        Assert.True((await _service.GetBySlugAsync(slug)).IsSuccess);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("not a slug!")]
    public async Task Get_by_unknown_or_malformed_slug_is_not_found(string slug) =>
        Assert.Equal(ErrorType.NotFound, (await _service.GetBySlugAsync(slug)).Error!.Type);

    [Fact]
    public async Task List_returns_projects_in_display_order()
    {
        await _service.CreateAsync(ValidCreate("second") with { DisplayOrder = 2 });
        await _service.CreateAsync(ValidCreate("first") with { DisplayOrder = 1 });

        var slugs = (await _service.ListAsync()).Select(project => project.Slug);

        Assert.Equal(["first", "second"], slugs);
    }
}
