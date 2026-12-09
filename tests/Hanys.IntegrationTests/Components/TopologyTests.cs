using Bunit;
using Bunit.TestDoubles;
using Hanys.Application.Common;
using Hanys.Application.Features.ServiceNodes;
using Hanys.Contracts.Requests;
using Hanys.Contracts.Responses;
using Hanys.Web.Components.Pages;
using Hanys.Web.Components.Topology;
using Hanys.Web.Realtime;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using static Hanys.IntegrationTests.Components.ComponentTestData;

namespace Hanys.IntegrationTests.Components;

internal static class TopologyData
{
    public static TopologyNodeResponse Node(string slug, string kind = "Service", string status = "Healthy", string? parent = null,
        TopologyNodeLive? live = null) =>
        new(slug, slug.ToUpperInvariant(), kind, status, parent, $"{slug} description",
            live ?? new TopologyNodeLive(Now.AddSeconds(-12), 7, "ok", null, null, null, null));

    public static TopologyResponse Topology(params TopologyNodeResponse[] nodes) =>
        new("Healthy", nodes, [], Now, IsLoaded: true);

    /// <summary>host → grafana, prometheus, postgresql; grafana depends on prometheus.</summary>
    public static TopologyResponse Homelab() => Topology(
            Node("docker-host", "Host", live: new TopologyNodeLive(Now, null, null, 12.5, 40, 8, 3600)),
            Node("grafana", parent: "docker-host"),
            Node("prometheus", parent: "docker-host"),
            Node("postgresql", status: "Unavailable", parent: "docker-host")) with
    {
        Dependencies = [new TopologyDependencyResponse("grafana", "prometheus")],
        OverallStatus = "Degraded"
    };
}

public sealed class TopologyLayoutTests
{
    [Fact]
    public void Hosts_sit_above_their_services_and_are_centred_over_them()
    {
        var layout = TopologyLayout.Compute(TopologyData.Homelab().Nodes);

        var host = layout.Find("docker-host")!;
        var children = new[] { "grafana", "postgresql", "prometheus" }.Select(slug => layout.Find(slug)!).ToList();

        Assert.All(children, child => Assert.True(child.Y > host.Y));
        Assert.Equal((children.Min(c => c.X) + children.Max(c => c.X)) / 2, host.X);
        Assert.Equal(children.Count, children.Select(c => c.X).Distinct().Count()); // No overlaps.
    }

    [Fact]
    public void Nodes_whose_parent_is_not_shown_become_roots()
    {
        var layout = TopologyLayout.Compute([TopologyData.Node("orphan", parent: "private-host")]);

        Assert.Equal(0, layout.Find("orphan")!.Depth);
    }

    [Fact]
    public void A_cycle_in_bad_data_does_not_hang_or_duplicate()
    {
        var layout = TopologyLayout.Compute([TopologyData.Node("a", parent: "b"), TopologyData.Node("b", parent: "a")]);

        Assert.True(layout.Nodes.Count <= 2);
    }

    [Fact]
    public void The_same_topology_always_gets_the_same_picture()
    {
        var first = TopologyLayout.Compute(TopologyData.Homelab().Nodes);
        var second = TopologyLayout.Compute(TopologyData.Homelab().Nodes.Reverse().ToList());

        Assert.Equal(first.Nodes.Select(n => (n.Node.Slug, n.X, n.Y)), second.Nodes.OrderBy(n => first.Nodes.ToList().FindIndex(f => f.Node.Slug == n.Node.Slug)).Select(n => (n.Node.Slug, n.X, n.Y)));
    }
}

public sealed class TopologyPageTests : BunitContext
{
    private readonly FakeTopologyUpdates _updates = new();
    private readonly FakeServiceStatusQueries _queries = new();

    public TopologyPageTests()
    {
        Services.AddSingleton<ITopologyUpdates>(_updates);
        Services.AddSingleton<TimeProvider>(new FakeTimeProvider(Now));
        Services.AddScoped<IServiceStatusQueries>(_ => _queries);
    }

    private IRenderedComponent<Topology> RenderAt(string url)
    {
        Services.GetRequiredService<BunitNavigationManager>().NavigateTo(url);
        return Render<Topology>();
    }

    [Fact]
    public void Shows_a_loading_state_until_the_structure_is_known()
    {
        _updates.Current = new TopologyResponse("Unknown", [], [], Now, IsLoaded: false);

        var page = RenderAt("/topology");

        Assert.Contains("Loading the topology", page.Find(".dash-state").TextContent);
    }

    [Fact]
    public void Says_so_when_nothing_is_public()
    {
        _updates.Current = TopologyData.Topology();

        Assert.Contains("No public nodes", RenderAt("/topology").Find(".dash-state").TextContent);
    }

    [Fact]
    public void Draws_every_node_with_its_health_and_the_relationships()
    {
        _updates.Current = TopologyData.Homelab();

        var page = RenderAt("/topology");

        Assert.Equal(4, page.FindAll("g.topo-node").Count);
        Assert.Equal(3, page.FindAll("path.topo-link").Count);       // host → each service
        Assert.Single(page.FindAll("path.topo-dependency"));         // grafana → prometheus
        Assert.Contains("status-unavailable", page.FindAll("g.topo-node").Single(n => n.GetAttribute("aria-label")!.StartsWith("POSTGRESQL", StringComparison.Ordinal)).ClassName);
        Assert.Equal("POSTGRESQL, service, Down", page.FindAll("g.topo-node")
            .Select(n => n.GetAttribute("aria-label")).Single(l => l!.StartsWith("POSTGRESQL", StringComparison.Ordinal)));
        Assert.Contains("Some systems degraded", page.Find(".topo-pill").TextContent);
    }

    [Fact]
    public void Selecting_a_node_puts_it_in_the_url_so_it_can_be_shared()
    {
        _updates.Current = TopologyData.Homelab();
        var page = RenderAt("/topology");

        page.FindAll("g.topo-node").Single(n => n.GetAttribute("aria-label")!.StartsWith("GRAFANA", StringComparison.Ordinal)).Click();

        Assert.EndsWith("/topology?node=grafana", Services.GetRequiredService<NavigationManager>().Uri);
    }

    [Fact]
    public void Nodes_can_be_selected_with_the_keyboard()
    {
        _updates.Current = TopologyData.Homelab();
        var page = RenderAt("/topology");

        page.FindAll("g.topo-node").Single(n => n.GetAttribute("aria-label")!.StartsWith("PROMETHEUS", StringComparison.Ordinal)).KeyDown("Enter");

        Assert.EndsWith("?node=prometheus", Services.GetRequiredService<NavigationManager>().Uri);
    }

    [Fact]
    public void A_selected_service_shows_its_relationships_live_check_and_availability()
    {
        _updates.Current = TopologyData.Homelab();

        var page = RenderAt("/topology?node=grafana");

        page.WaitForAssertion(() => Assert.Contains("99.5%", page.Find(".topo-availability").TextContent));
        var details = page.Find(".topo-details");
        Assert.Contains("GRAFANA", details.QuerySelector("h2")!.TextContent);
        Assert.Contains("DOCKER-HOST", Fact(page, "Runs on"));
        Assert.Contains("PROMETHEUS", Fact(page, "Depends on"));
        Assert.Contains("12 s ago", Fact(page, "Last check"));
        Assert.Contains("Timed out", details.QuerySelector(".topo-changes")!.TextContent);
        Assert.Equal("grafana", Assert.Single(_queries.Calls));
    }

    [Fact]
    public void A_selected_host_shows_its_metrics_and_what_runs_on_it()
    {
        _updates.Current = TopologyData.Homelab();

        var page = RenderAt("/topology?node=docker-host");

        Assert.Equal("13%", Fact(page, "CPU")); // 12.5 rounds away from zero.
        Assert.Contains("GRAFANA", Fact(page, "Runs"));
        Assert.Empty(_queries.Calls); // Hosts have no health-check history to load.
    }

    [Fact]
    public void Live_updates_redraw_the_topology()
    {
        _updates.Current = TopologyData.Homelab();
        var page = RenderAt("/topology");

        page.InvokeAsync(() => _updates.PublishAsync(TopologyData.Homelab() with
        {
            Nodes = TopologyData.Homelab().Nodes.Select(n => n with { Status = "Healthy" }).ToList(),
            OverallStatus = "Healthy"
        }));

        page.WaitForAssertion(() => Assert.Contains("All systems healthy", page.Find(".topo-pill").TextContent));
        Assert.Empty(page.FindAll("g.status-unavailable"));
    }

    [Fact]
    public void The_history_reloads_when_the_selected_node_changes_status()
    {
        _updates.Current = TopologyData.Homelab();
        var page = RenderAt("/topology?node=postgresql");
        page.WaitForAssertion(() => Assert.Single(_queries.Calls));

        page.InvokeAsync(() => _updates.PublishAsync(TopologyData.Homelab() with
        {
            Nodes = TopologyData.Homelab().Nodes.Select(n => n.Slug == "postgresql" ? n with { Status = "Healthy" } : n).ToList()
        }));

        page.WaitForAssertion(() => Assert.Equal(2, _queries.Calls.Count));
    }

    [Fact]
    public void A_history_failure_does_not_break_the_details()
    {
        _queries.Fail = true;
        _updates.Current = TopologyData.Homelab();

        var page = RenderAt("/topology?node=grafana");

        page.WaitForAssertion(() => Assert.Contains("History is unavailable", page.Find(".topo-details").TextContent));
        Assert.Contains("PROMETHEUS", Fact(page, "Depends on"));
    }

    [Fact]
    public async Task Leaving_the_page_unsubscribes()
    {
        _updates.Current = TopologyData.Homelab();
        RenderAt("/topology");
        Assert.Equal(1, _updates.SubscriberCount);

        await DisposeComponentsAsync();

        Assert.Equal(0, _updates.SubscriberCount);
    }

    [Fact]
    public void The_list_view_has_the_same_nodes_nested_under_their_host()
    {
        _updates.Current = TopologyData.Homelab();

        var page = RenderAt("/topology");

        var host = page.Find(".topo-list > li");
        Assert.Contains("DOCKER-HOST", host.QuerySelector(".topo-list-name")!.TextContent);
        Assert.Equal(3, host.QuerySelectorAll("ul > li").Length);
        Assert.Contains("depends on PROMETHEUS", page.Find(".topo-list").TextContent);
    }

    private static string Fact(IRenderedComponent<Topology> page, string term)
    {
        var terms = page.FindAll(".topo-facts dt").ToList();
        var index = terms.FindIndex(dt => dt.TextContent == term);
        Assert.True(index >= 0, $"No '{term}' in the details.");
        return page.FindAll(".topo-facts dd")[index].TextContent;
    }

    private sealed class FakeTopologyUpdates : ITopologyUpdates
    {
        private readonly List<Func<TopologyResponse, Task>> _subscribers = [];

        public TopologyResponse Current { get; set; } = TopologyData.Topology();

        public int SubscriberCount => _subscribers.Count;

        public TopologyResponse GetCurrent() => Current;

        public IDisposable Subscribe(Func<TopologyResponse, Task> onUpdate)
        {
            _subscribers.Add(onUpdate);
            return new Unsubscribe(() => _subscribers.Remove(onUpdate));
        }

        public async Task PublishAsync(TopologyResponse update)
        {
            Current = update;
            foreach (var subscriber in _subscribers.ToList())
            {
                await subscriber(update);
            }
        }

        private sealed class Unsubscribe(Action action) : IDisposable
        {
            public void Dispose() => action();
        }
    }

    private sealed class FakeServiceStatusQueries : IServiceStatusQueries
    {
        public List<string> Calls { get; } = [];

        public bool Fail { get; set; }

        public Task<Result<ServiceStatusHistoryResponse>> GetHistoryAsync(string slug, ServiceHistoryRequest request, CancellationToken cancellationToken = default)
        {
            Calls.Add(slug);
            if (Fail)
            {
                throw new InvalidOperationException("database is down");
            }

            return Task.FromResult(Result<ServiceStatusHistoryResponse>.Success(new ServiceStatusHistoryResponse(
                slug, Now.AddDays(-1), Now, "Healthy", 99.5, 85968, 432, 0,
                [new ServiceStatusChangeResponse("Healthy", "Unavailable", Now.AddHours(-3), "timeout"),
                 new ServiceStatusChangeResponse("Unavailable", "Healthy", Now.AddHours(-3).AddMinutes(7), "ok")])));
        }

        public Task<ServiceStatusOverviewResponse> GetOverviewAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<Result<ServiceNodeResponse>> GetBySlugAsync(string slug, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
