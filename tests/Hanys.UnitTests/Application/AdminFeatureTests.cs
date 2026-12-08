using Hanys.Application.Common;
using Hanys.Application.Features.Audit;
using Hanys.Application.Features.GitHubSync;
using Hanys.Application.Features.Maintenance;
using Hanys.Application.Features.Management;
using Hanys.Application.Interfaces.Management;
using Hanys.Application.Features.Projects;
using Hanys.Contracts.Requests;
using Hanys.Domain.Common;
using Hanys.Domain.Entities;
using Microsoft.Extensions.Time.Testing;

namespace Hanys.UnitTests.Application;

public sealed class AuditLogEntryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Overlong_text_is_cut_so_an_audit_entry_never_blocks_the_change_it_records()
    {
        var entry = AuditLogEntry.Create(Now, null, new string('a', 500), "project.updated", new string('t', 500), new string('d', 5000));

        Assert.Equal(AuditLogEntry.ActorNameMaxLength, entry.ActorName.Length);
        Assert.Equal(AuditLogEntry.TargetMaxLength, entry.Target!.Length);
        Assert.Equal(AuditLogEntry.DetailsMaxLength, entry.Details!.Length);
        Assert.EndsWith("…", entry.Details);
    }

    [Fact]
    public void An_action_is_required() =>
        Assert.Throws<DomainValidationException>(() => AuditLogEntry.Create(Now, null, "system", " ", null, null));
}

public sealed class SourceRepositoryCustomDescriptionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static SourceRepositoryInfo Info(string? description) => new(
        "hanys", "octo-dev/hanys", description, new Uri("https://github.com/octo-dev/hanys"), null, "C#", [],
        1, 0, 0, 10, false, false, "main", new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero), Now);

    [Fact]
    public void A_custom_description_replaces_GitHubs_on_the_site_and_survives_a_sync()
    {
        var repository = SourceRepository.Create(1, Info("From GitHub."), Now);

        Assert.True(repository.SetCustomDescription("  My own words.  ", Now));
        repository.Update(Info("Changed on GitHub."), Now.AddHours(1));

        Assert.Equal("My own words.", repository.CustomDescription);
        Assert.Equal("Changed on GitHub.", repository.Description);
        Assert.Equal("My own words.", repository.DisplayDescription);
        Assert.Equal(Now, repository.CustomDescriptionUpdatedAtUtc);
    }

    [Fact]
    public void Blank_text_goes_back_to_GitHubs_description()
    {
        var repository = SourceRepository.Create(1, Info("From GitHub."), Now);
        repository.SetCustomDescription("Mine.", Now);

        Assert.True(repository.SetCustomDescription("   ", Now));

        Assert.Null(repository.CustomDescription);
        Assert.Equal("From GitHub.", repository.DisplayDescription);
    }

    [Fact]
    public void Setting_the_same_text_is_not_a_change()
    {
        var repository = SourceRepository.Create(1, Info(null), Now);
        repository.SetCustomDescription("Mine.", Now);

        Assert.False(repository.SetCustomDescription(" Mine. ", Now.AddMinutes(1)));
        Assert.Equal(Now, repository.CustomDescriptionUpdatedAtUtc);
    }

    [Fact]
    public void A_custom_description_has_the_same_length_limit() =>
        Assert.Throws<DomainValidationException>(() =>
            SourceRepository.Create(1, Info(null), Now).SetCustomDescription(new string('x', SourceRepository.DescriptionMaxLength + 1), Now));
}

public sealed class ManualSyncRequestTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Nothing_can_be_requested_without_a_running_scheduler() =>
        Assert.Equal(ManualSyncRequest.SchedulerNotRunning, new GitHubSyncState().RequestRun(Now));

    [Fact]
    public void A_request_wakes_the_scheduler_once()
    {
        var state = new GitHubSyncState();
        state.MarkSchedulerActive(true);
        var wake = state.RunRequested;

        Assert.Equal(ManualSyncRequest.Accepted, state.RequestRun(Now));
        Assert.True(wake.IsCompleted);
        Assert.True(state.IsRunRequested);
        Assert.Equal(ManualSyncRequest.AlreadyRequested, state.RequestRun(Now.AddMinutes(5)));

        state.ConsumeRunRequest();
        Assert.False(state.IsRunRequested);
        Assert.False(state.RunRequested.IsCompleted);
    }

    [Fact]
    public void A_request_during_a_run_is_refused()
    {
        var state = new GitHubSyncState();
        state.MarkSchedulerActive(true);
        state.MarkStarted(Now);

        Assert.Equal(ManualSyncRequest.AlreadyRunning, state.RequestRun(Now));
    }

    [Fact]
    public void Manual_runs_are_at_least_a_minute_apart()
    {
        var state = new GitHubSyncState();
        state.MarkSchedulerActive(true);
        state.RequestRun(Now);
        state.ConsumeRunRequest();

        Assert.Equal(ManualSyncRequest.TooSoon, state.RequestRun(Now.AddSeconds(59)));
        Assert.Equal(ManualSyncRequest.Accepted, state.RequestRun(Now + GitHubSyncState.ManualRunCooldown));
    }
}

public sealed class AdminServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _time = new(Now);
    private readonly InMemoryAuditLogRepository _audit = new();
    private readonly FakeUnitOfWork _unitOfWork = new();

    private AuditTrail Audit() => new(_audit, new FixedActor(), _time);

    [Fact]
    public async Task Turning_maintenance_on_saves_audits_and_applies_it()
    {
        var modes = new InMemoryMaintenanceModeRepository();
        var state = new MaintenanceState();
        var service = new MaintenanceService(modes, _unitOfWork, Audit(), new FixedActor(), state, _time);

        var result = await service.SetAsync(true, " Upgrading the database. ");

        Assert.True(result.IsSuccess);
        Assert.True(state.Current.IsEnabled);
        Assert.Equal("Upgrading the database.", state.Current.Message);
        Assert.Equal("octo-admin", modes.Item!.ChangedBy);
        Assert.Equal(1, _unitOfWork.SaveCount);
        var entry = Assert.Single(_audit.Items);
        Assert.Equal(AuditActions.MaintenanceEnabled, entry.Action);
        Assert.Equal(FixedActor.Admin.Id, entry.ActorId);
    }

    [Fact]
    public async Task A_failed_save_leaves_the_site_as_it_was()
    {
        var state = new MaintenanceState();
        _unitOfWork.FailNextSaveWith = new InvalidOperationException("database down");
        var service = new MaintenanceService(new InMemoryMaintenanceModeRepository(), _unitOfWork, Audit(), new FixedActor(), state, _time);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SetAsync(true, null));

        Assert.False(state.Current.IsEnabled);
    }

    [Fact]
    public async Task An_overlong_maintenance_message_is_a_validation_error()
    {
        var service = new MaintenanceService(new InMemoryMaintenanceModeRepository(), _unitOfWork, Audit(), new FixedActor(), new MaintenanceState(), _time);

        var result = await service.SetAsync(true, new string('x', MaintenanceMode.MessageMaxLength + 1));

        Assert.Equal(["message"], result.Error!.Fields!.Keys);
        Assert.Equal(0, _unitOfWork.SaveCount);
        Assert.Empty(_audit.Items);
    }

    [Fact]
    public async Task Setting_a_repository_description_audits_saves_and_clears_the_public_cache()
    {
        var repositories = new InMemorySourceRepositoryRepository();
        repositories.Add(SourceRepository.Create(7, new SourceRepositoryInfo(
            "hanys", "octo-dev/hanys", "From GitHub.", new Uri("https://github.com/octo-dev/hanys"), null, null, [],
            0, 0, 0, 0, false, false, "main", Now.AddYears(-1), Now), Now));
        var cache = new FakeHybridCache();
        var admin = new RepositoryAdministration(repositories, _unitOfWork, Audit(), cache, new GitHubSyncState(), _time);

        Assert.True((await admin.SetDescriptionAsync(7, "Mine.")).IsSuccess);
        Assert.True((await admin.SetDescriptionAsync(7, "Mine.")).IsSuccess); // unchanged: no second save
        Assert.True((await admin.SetDescriptionAsync(7, "")).IsSuccess);

        Assert.Equal([AuditActions.RepositoryDescriptionSet, AuditActions.RepositoryDescriptionCleared], _audit.Items.Select(entry => entry.Action));
        Assert.Equal(2, _unitOfWork.SaveCount);
        Assert.Equal([GitHubSynchronizer.CacheTag, GitHubSynchronizer.CacheTag], cache.RemovedTags);
    }

    [Fact]
    public async Task An_unknown_repository_or_overlong_description_is_refused()
    {
        var admin = new RepositoryAdministration(new InMemorySourceRepositoryRepository(), _unitOfWork, Audit(), new FakeHybridCache(), new GitHubSyncState(), _time);

        Assert.Equal(ErrorType.NotFound, (await admin.SetDescriptionAsync(99, "x")).Error!.Type);
        Assert.Equal(ErrorType.Validation, (await admin.SetDescriptionAsync(99, new string('x', 1001))).Error!.Type);
        Assert.Empty(_audit.Items);
    }

    [Fact]
    public async Task Only_an_accepted_sync_request_is_audited()
    {
        var state = new GitHubSyncState();
        var admin = new RepositoryAdministration(new InMemorySourceRepositoryRepository(), _unitOfWork, Audit(), new FakeHybridCache(), state, _time);

        Assert.Equal(ManualSyncRequest.SchedulerNotRunning, await admin.RequestSyncAsync());
        state.MarkSchedulerActive(true);
        Assert.Equal(ManualSyncRequest.Accepted, await admin.RequestSyncAsync());

        Assert.Equal(AuditActions.GitHubSyncRequested, Assert.Single(_audit.Items).Action);
    }

    [Fact]
    public async Task Project_changes_are_audited_with_the_slug_and_the_actor()
    {
        var service = new ProjectService(new InMemoryProjectRepository(), _unitOfWork, Audit(), _time);

        var created = await service.CreateAsync(new CreateProjectRequest("Hanys", "hanys", "A portfolio.", null, 1));
        await service.UpdateAsync(created.Value.Id, new UpdateProjectRequest("Hanys", "hanys-site", "A portfolio.", null, 1));
        await service.DeleteAsync(created.Value.Id);

        Assert.Equal(
            [(AuditActions.ProjectCreated, "hanys"), (AuditActions.ProjectUpdated, "hanys-site"), (AuditActions.ProjectDeleted, "hanys-site")],
            _audit.Items.Select(entry => (entry.Action, entry.Target!)));
        Assert.Contains("renamed from hanys", _audit.Items[1].Details);
        Assert.All(_audit.Items, entry => Assert.Equal("octo-admin", entry.ActorName));
    }

    [Fact]
    public async Task A_rejected_project_change_leaves_no_audit_entry()
    {
        var service = new ProjectService(new InMemoryProjectRepository(), _unitOfWork, Audit(), _time);

        await service.CreateAsync(new CreateProjectRequest("", "Not A Slug", null, null, 0));

        Assert.Empty(_audit.Items);
    }
}

public sealed class ContainerManagementTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);

    private readonly InMemoryAuditLogRepository _audit = new();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly ScriptedAgent _agent = new();

    private ContainerManagement Management() =>
        new(_agent, new AuditTrail(_audit, new FixedActor(), new FakeTimeProvider(Now)), _unitOfWork);

    [Fact]
    public async Task A_successful_restart_is_audited_with_the_container_and_duration()
    {
        _agent.Restart = new ContainerRestart("hanys-prometheus", Now, TimeSpan.FromSeconds(2.5));

        var result = await Management().RestartAsync("hanys-prometheus");

        Assert.True(result.IsSuccess);
        var entry = Assert.Single(_audit.Items);
        Assert.Equal((AuditActions.ContainerRestarted, "hanys-prometheus", "Took 2.5 s.", "octo-admin"),
            (entry.Action, entry.Target!, entry.Details!, entry.ActorName));
        Assert.Equal(1, _unitOfWork.SaveCount);
    }

    [Fact]
    public async Task A_refused_or_failed_restart_is_audited_with_the_reason()
    {
        _agent.Restart = AgentErrors.NotAllowed;

        await Management().RestartAsync("hanys-web");

        var entry = Assert.Single(_audit.Items);
        Assert.Equal((AuditActions.ContainerRestartFailed, "hanys-web", "agent.not_allowed"), (entry.Action, entry.Target!, entry.Details!));
    }

    [Fact]
    public async Task Nothing_is_audited_when_no_agent_is_configured()
    {
        _agent.Restart = AgentErrors.NotConfigured;

        await Management().RestartAsync("hanys-prometheus");

        Assert.Empty(_audit.Items);
        Assert.Equal(0, _unitOfWork.SaveCount);
    }

    [Fact]
    public async Task Listing_containers_passes_the_agents_answer_through_without_auditing()
    {
        _agent.Containers = Result<IReadOnlyList<ManagedContainer>>.Success(
            [new ManagedContainer("hanys-prometheus", "running", "healthy", Now, CanRestart: true)]);

        var result = await Management().ListAsync();

        Assert.Equal("hanys-prometheus", Assert.Single(result.Value).Name);
        Assert.Empty(_audit.Items);
    }

    [Fact]
    public async Task An_agent_error_is_returned_not_thrown()
    {
        _agent.Containers = AgentErrors.NotConfigured;

        var result = await Management().ListAsync();

        Assert.Equal(AgentErrors.NotConfigured, result.Error);
    }

    private sealed class ScriptedAgent : IInfrastructureAgent
    {
        public Result<ContainerRestart> Restart { get; set; } = AgentErrors.NotConfigured;

        public Result<IReadOnlyList<ManagedContainer>> Containers { get; set; } = Result<IReadOnlyList<ManagedContainer>>.Success([]);

        public bool IsConfigured => true;

        public Task<Result<IReadOnlyList<ManagedContainer>>> ListContainersAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Containers);

        public Task<Result<ContainerRestart>> RestartContainerAsync(string name, CancellationToken cancellationToken = default) =>
            Task.FromResult(Restart);
    }
}
