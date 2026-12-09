using Hanys.Application.Common;
using Hanys.Application.Features.Monitoring;
using Hanys.Application.Features.ServiceHealth;
using Hanys.Application.Features.Topology;
using Hanys.Domain.Entities;
using Hanys.Domain.Enums;
using Hanys.Domain.ValueObjects;
using Microsoft.Extensions.Time.Testing;

namespace Hanys.UnitTests.Application;

/// <summary>The rules for what the public topology shows, and with which status.</summary>
public sealed class TopologyBuilderTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

    private readonly List<ServiceNode> _nodes = [];
    private readonly List<ServiceHealthSnapshot> _checks = [];
    private readonly List<MonitoredServiceDefinition> _definitions = [];
    private MonitoringSnapshot? _metrics;
    private MonitoringHealth _metricsHealth = MonitoringHealth.Healthy;

    private ServiceNode Node(string slug, ServiceNodeKind kind = ServiceNodeKind.Service, bool isPublic = true,
        ServiceNode? parent = null, ServiceStatus stored = ServiceStatus.Unknown)
    {
        var node = ServiceNode.Create(slug, Slug.Create(slug), $"{slug} description", Now, kind, isPublic);
        node.ChangeStatus(stored);
        if (parent is not null)
        {
            node.AttachTo(parent);
        }

        _nodes.Add(node);
        return node;
    }

    private Hanys.Contracts.Responses.TopologyResponse Build() =>
        TopologyBuilder.Build(_nodes, _checks, _metrics, _metricsHealth, _definitions, Now);

    [Fact]
    public void Before_the_structure_is_loaded_the_topology_says_so()
    {
        var topology = TopologyBuilder.Build(null, [], null, MonitoringHealth.Starting, [], Now);

        Assert.False(topology.IsLoaded);
        Assert.Empty(topology.Nodes);
    }

    [Fact]
    public void Only_public_nodes_are_shown()
    {
        Node("grafana");
        Node("vaultwarden", isPublic: false);

        Assert.Equal(["grafana"], Build().Nodes.Select(n => n.Slug));
    }

    [Fact]
    public void A_private_parent_is_never_named()
    {
        var secretHost = Node("secret-host", ServiceNodeKind.Host, isPublic: false);
        Node("app", parent: secretHost);

        Assert.Null(Assert.Single(Build().Nodes).ParentSlug);
    }

    [Fact]
    public void Public_children_keep_their_public_parent()
    {
        var host = Node("docker-host", ServiceNodeKind.Host);
        Node("app", parent: host);

        Assert.Equal("docker-host", Build().Nodes.Single(n => n.Slug == "app").ParentSlug);
    }

    [Fact]
    public void Dependencies_are_only_shown_between_public_nodes()
    {
        Node("grafana");
        Node("prometheus");
        Node("secret-db", isPublic: false);
        _definitions.Add(new MonitoredServiceDefinition { Slug = "grafana", Name = "G", DependsOn = ["prometheus", "secret-db"] });
        _definitions.Add(new MonitoredServiceDefinition { Slug = "secret-db", Name = "S", DependsOn = ["prometheus"] });

        var dependency = Assert.Single(Build().Dependencies);

        Assert.Equal(("grafana", "prometheus"), (dependency.From, dependency.To));
    }

    [Fact]
    public void A_service_shows_its_live_check_and_falls_back_to_its_stored_status()
    {
        Node("checked", stored: ServiceStatus.Healthy);
        Node("not-checked-yet", stored: ServiceStatus.Degraded);
        _checks.Add(new ServiceHealthSnapshot("checked", ServiceStatus.Unavailable, Now, 4999, "timeout", 2));

        var nodes = Build().Nodes.ToDictionary(n => n.Slug);

        Assert.Equal("Unavailable", nodes["checked"].Status);
        Assert.Equal(("timeout", 4999.0), (nodes["checked"].Live.LastResult, nodes["checked"].Live.ResponseMs));
        Assert.Equal("Degraded", nodes["not-checked-yet"].Status);
        Assert.Null(nodes["not-checked-yet"].Live.LastCheckedAtUtc);
    }

    [Theory]
    [InlineData(MonitoringHealth.Healthy, "Healthy")]
    [InlineData(MonitoringHealth.Degraded, "Degraded")]
    [InlineData(MonitoringHealth.Unavailable, "Unavailable")]
    [InlineData(MonitoringHealth.Starting, "Unknown")]
    public void A_host_status_follows_its_metrics(MonitoringHealth health, string expected)
    {
        Node("docker-host", ServiceNodeKind.Host);
        _metrics = new MonitoringSnapshot([FakeMonitoringService.Host(Now, name: "docker-host", cpu: 12.34)], [], Now);
        _metricsHealth = health;

        var host = Assert.Single(Build().Nodes);

        Assert.Equal(expected, host.Status);
        Assert.Equal(12.3, host.Live.CpuPercent);
        Assert.Equal(3 * 3600, host.Live.UptimeSeconds);
    }

    [Fact]
    public void A_host_without_metrics_keeps_its_stored_status()
    {
        Node("other-host", ServiceNodeKind.Host, stored: ServiceStatus.Unknown);
        _metrics = new MonitoringSnapshot([FakeMonitoringService.Host(Now, name: "docker-host")], [], Now);

        var host = Assert.Single(Build().Nodes);

        Assert.Equal("Unknown", host.Status);
        Assert.Null(host.Live.CpuPercent);
    }

    [Fact]
    public void The_overall_status_rolls_up_the_visible_nodes_only()
    {
        Node("a", stored: ServiceStatus.Healthy);
        Node("b", stored: ServiceStatus.Healthy);
        Node("private-down", isPublic: false, stored: ServiceStatus.Unavailable);

        Assert.Equal("Healthy", Build().OverallStatus);

        Node("c", stored: ServiceStatus.Unavailable);
        Assert.Equal("Degraded", Build().OverallStatus);
    }
}

public sealed class ChangeSignalTests
{
    private readonly FakeTimeProvider _time = new();

    [Fact]
    public async Task A_waiter_wakes_up_when_signalled()
    {
        var signal = new ChangeSignal(_time);
        var wait = signal.WaitForChangeAsync(signal.Version, TimeSpan.FromHours(1), CancellationToken.None);

        signal.Signal();

        Assert.True(await wait.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task A_missed_signal_is_noticed_through_the_version()
    {
        var signal = new ChangeSignal(_time);
        var known = signal.Version;
        signal.Signal();

        Assert.True(await signal.WaitForChangeAsync(known, TimeSpan.FromHours(1), CancellationToken.None));
    }

    [Fact]
    public async Task The_timeout_returns_false()
    {
        var signal = new ChangeSignal(_time);
        var wait = signal.WaitForChangeAsync(signal.Version, TimeSpan.FromSeconds(3), CancellationToken.None);

        _time.Advance(TimeSpan.FromSeconds(3));

        Assert.False(await wait.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void Every_recorded_check_moves_the_health_tracker_version()
    {
        var tracker = new ServiceHealthTracker(_time);
        var service = new MonitoredServiceDefinition { Slug = "app", Name = "App" };
        var before = tracker.Version;

        tracker.Record(service, new Hanys.Application.Interfaces.Monitoring.ProbeResult(true, TimeSpan.Zero, "ok"), DateTimeOffset.UnixEpoch);

        Assert.True(tracker.Version > before);
    }
}

public sealed class DependsOnValidationTests
{
    [Fact]
    public void A_service_cannot_depend_on_itself() =>
        Assert.Contains(new MonitoredServiceDefinition
        {
            Slug = "app", Name = "App", Url = new Uri("http://x/"), DependsOn = ["app"]
        }.Validate(), e => e.Contains("itself"));

    [Fact]
    public void Dependencies_must_be_slugs() =>
        Assert.Contains(new MonitoredServiceDefinition
        {
            Slug = "app", Name = "App", Url = new Uri("http://x/"), DependsOn = ["Not A Slug"]
        }.Validate(), e => e.Contains("DependsOn"));
}
