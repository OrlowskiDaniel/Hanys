using Hanys.Application.Features.ServiceHealth;
using Hanys.Application.Interfaces.Monitoring;
using Hanys.Domain.Entities;
using Hanys.Domain.Enums;
using Hanys.Domain.ValueObjects;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Hanys.UnitTests.Application;

public sealed class ServiceHealthTrackerTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
    private static readonly MonitoredServiceDefinition Service = new()
    {
        Slug = "app", Name = "App", FailureThreshold = 2, SlowAfter = TimeSpan.FromSeconds(1)
    };

    private readonly ServiceHealthTracker _tracker = new();

    private static ProbeResult Ok(double ms = 50) => new(true, TimeSpan.FromMilliseconds(ms), "ok");
    private static ProbeResult Fail(string code = "timeout") => new(false, TimeSpan.FromSeconds(5), code);

    private ServiceStatus Check(ProbeResult result) => _tracker.Record(Service, result, Now).Snapshot.Status;

    [Fact]
    public void A_fast_answer_is_healthy_and_a_slow_one_degraded()
    {
        Assert.Equal(ServiceStatus.Healthy, Check(Ok(50)));
        Assert.Equal(ServiceStatus.Degraded, Check(Ok(1500)));
        Assert.Equal("slow", _tracker.Get("app")!.LastCode);
    }

    [Fact]
    public void One_failed_check_does_not_flap_the_status()
    {
        Check(Ok());

        Assert.Equal(ServiceStatus.Healthy, Check(Fail()));    // 1 of 2: still Healthy
        Assert.Equal(ServiceStatus.Unavailable, Check(Fail())); // 2 of 2: Unavailable
        Assert.Equal(2, _tracker.Get("app")!.ConsecutiveFailures);
    }

    [Fact]
    public void One_success_recovers_and_resets_the_failure_count()
    {
        Check(Fail());
        Check(Fail());

        Assert.Equal(ServiceStatus.Healthy, Check(Ok()));
        Assert.Equal(0, _tracker.Get("app")!.ConsecutiveFailures);
    }

    [Fact]
    public void Services_are_tracked_independently()
    {
        var other = new MonitoredServiceDefinition { Slug = "other", Name = "Other", FailureThreshold = 1 };

        _tracker.Record(other, Fail(), Now);
        Check(Ok());

        Assert.Equal(ServiceStatus.Unavailable, _tracker.Get("other")!.Status);
        Assert.Equal(ServiceStatus.Healthy, _tracker.Get("app")!.Status);
    }

    [Fact]
    public void A_status_stays_pending_until_it_is_stored()
    {
        var first = _tracker.Record(Service, Ok(), Now);
        Assert.Equal("ok", first.PendingReason);

        // Not stored (e.g. the database is down): the next check asks again.
        Assert.NotNull(_tracker.Record(Service, Ok(), Now).PendingReason);

        _tracker.MarkStored("app", ServiceStatus.Healthy);
        Assert.Null(_tracker.Record(Service, Ok(), Now).PendingReason);
    }
}

public sealed class ServiceCheckOptionsTests
{
    private static MonitoredServiceDefinition Valid() => new()
    {
        Slug = "app", Name = "App", Type = ServiceCheckType.Http, Url = new Uri("http://127.0.0.1:8080/health")
    };

    [Fact]
    public void A_valid_definition_has_no_errors() => Assert.Empty(new ServiceCheckOptions { Services = [Valid()] }.Validate());

    [Fact]
    public void Each_bad_setting_is_reported()
    {
        var bad = Valid();
        bad.Slug = "Not A Slug";
        bad.Url = new Uri("ftp://x/");
        bad.Timeout = TimeSpan.FromMinutes(5); // Longer than the 30 s interval.
        bad.FailureThreshold = 0;

        var errors = new ServiceCheckOptions { Services = [bad] }.Validate().ToList();

        Assert.Contains(errors, e => e.Contains("Slug"));
        Assert.Contains(errors, e => e.Contains("Url"));
        Assert.Contains(errors, e => e.Contains("Timeout"));
        Assert.Contains(errors, e => e.Contains("FailureThreshold"));
    }

    [Fact]
    public void Tcp_checks_need_a_host_and_port()
    {
        var tcp = Valid();
        tcp.Type = ServiceCheckType.Tcp;
        tcp.Port = 0;

        Assert.Contains(new ServiceCheckOptions { Services = [tcp] }.Validate(), e => e.Contains("Tcp"));
    }

    [Theory]
    [InlineData(5000, 2000)]  // Default timeout: 2 s.
    [InlineData(1000, 500)]   // Short timeout: half of it, so the config stays valid.
    public void Slow_after_defaults_relative_to_the_timeout(int timeoutMs, int expectedMs)
    {
        var definition = Valid();
        definition.Timeout = TimeSpan.FromMilliseconds(timeoutMs);

        Assert.Equal(TimeSpan.FromMilliseconds(expectedMs), definition.EffectiveSlowAfter);
        Assert.Empty(new ServiceCheckOptions { Services = [definition] }.Validate());
    }

    [Fact]
    public void An_explicit_slow_after_longer_than_the_timeout_is_rejected()
    {
        var definition = Valid();
        definition.SlowAfter = TimeSpan.FromSeconds(10);

        Assert.Contains(new ServiceCheckOptions { Services = [definition] }.Validate(), e => e.Contains("SlowAfter"));
    }

    [Fact]
    public void Duplicate_slugs_are_rejected() =>
        Assert.Contains(new ServiceCheckOptions { Services = [Valid(), Valid()] }.Validate(), e => e.Contains("more than once"));
}

public sealed class ServiceDefinitionSyncTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

    private readonly InMemoryServiceNodeRepository _nodes = new();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly ServiceCheckOptions _options = new();

    private ServiceDefinitionSync Sync() => new(Options.Create(_options), _nodes, _unitOfWork, new FakeTimeProvider(Now),
        NullLogger<ServiceDefinitionSync>.Instance);

    private static MonitoredServiceDefinition Definition(string slug, bool isPublic = false, string? parent = null) => new()
    {
        Slug = slug, Name = slug.ToUpperInvariant(), Public = isPublic, Parent = parent,
        Url = new Uri("http://127.0.0.1/")
    };

    [Fact]
    public async Task New_definitions_become_nodes_with_their_visibility()
    {
        _options.Services = [Definition("grafana", isPublic: true), Definition("vaultwarden")];

        await Sync().SyncAsync(CancellationToken.None);

        Assert.True(_nodes.Items.Single(n => n.Slug.Value == "grafana").IsPublic);
        Assert.False(_nodes.Items.Single(n => n.Slug.Value == "vaultwarden").IsPublic);
        Assert.Equal(1, _unitOfWork.SaveCount);
    }

    [Fact]
    public async Task Changed_definitions_update_the_existing_node_and_keep_its_status()
    {
        var existing = ServiceNode.Create("Old name", Slug.Create("grafana"), null, Now);
        existing.ChangeStatus(ServiceStatus.Healthy);
        _nodes.Add(existing);
        _options.Services = [Definition("grafana", isPublic: true)];

        await Sync().SyncAsync(CancellationToken.None);

        var node = Assert.Single(_nodes.Items);
        Assert.Equal(("GRAFANA", true, ServiceStatus.Healthy), (node.Name, node.IsPublic, node.Status));
    }

    [Fact]
    public async Task A_service_is_attached_to_its_parent_once_the_parent_exists()
    {
        _options.Services = [Definition("grafana", parent: "docker-host")];

        Assert.False(await Sync().SyncAsync(CancellationToken.None)); // Reports the missing parent, so it's retried soon.
        Assert.Null(_nodes.Items.Single().ParentId);

        var host = ServiceNode.Create("docker-host", Slug.Create("docker-host"), null, Now, ServiceNodeKind.Host, isPublic: true);
        _nodes.Add(host);
        Assert.True(await Sync().SyncAsync(CancellationToken.None));

        Assert.Equal(host.Id, _nodes.Items.Single(n => n.Slug.Value == "grafana").ParentId);
    }
}

public sealed class ServiceHealthCheckerTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
    private static readonly MonitoredServiceDefinition Service = new() { Slug = "app", Name = "App", FailureThreshold = 1 };

    private readonly ScriptedProbe _probe = new();
    private readonly ServiceHealthTracker _tracker = new();
    private readonly InMemoryServiceNodeRepository _nodes = new();
    private readonly InMemoryServiceStatusChangeRepository _history = new();
    private readonly FakeUnitOfWork _unitOfWork = new();

    public ServiceHealthCheckerTests() => _nodes.Add(ServiceNode.Create("App", Slug.Create("app"), null, Now));

    private Task<ServiceHealthSnapshot> CheckAsync() =>
        new ServiceHealthChecker(_probe, _tracker, _nodes, _history, _unitOfWork, new FakeTimeProvider(Now),
            NullLogger<ServiceHealthChecker>.Instance).CheckAsync(Service, CancellationToken.None);

    [Fact]
    public async Task Status_changes_are_stored_as_history_but_unchanged_checks_are_not()
    {
        _probe.Next = new ProbeResult(true, TimeSpan.FromMilliseconds(10), "ok");
        await CheckAsync();
        await CheckAsync();
        _probe.Next = new ProbeResult(false, TimeSpan.FromSeconds(5), "http_503");
        await CheckAsync();

        Assert.Equal([ServiceStatus.Healthy, ServiceStatus.Unavailable], _history.Items.Select(c => c.ToStatus));
        Assert.Equal("http_503", _history.Items[1].Reason);
        Assert.Equal(ServiceStatus.Unavailable, _nodes.Items.Single().Status);
    }

    [Fact]
    public async Task A_failed_write_is_retried_on_the_next_check()
    {
        _probe.Next = new ProbeResult(true, TimeSpan.FromMilliseconds(10), "ok");
        _unitOfWork.FailNextSaveWith = new InvalidOperationException("database down");

        var snapshot = await CheckAsync(); // Live status still updates.
        Assert.Equal(ServiceStatus.Healthy, snapshot.Status);
        Assert.Equal(0, _unitOfWork.SaveCount);

        await CheckAsync();

        Assert.Equal(1, _unitOfWork.SaveCount);
        Assert.Equal(ServiceStatus.Healthy, _nodes.Items.Single().Status);
    }

    private sealed class ScriptedProbe : IServiceProbe
    {
        public ProbeResult Next { get; set; } = new(true, TimeSpan.Zero, "ok");

        public Task<ProbeResult> ProbeAsync(MonitoredServiceDefinition service, CancellationToken cancellationToken) =>
            Task.FromResult(Next);
    }
}
