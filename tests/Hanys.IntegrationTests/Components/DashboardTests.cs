using Bunit;
using Hanys.Application.Features.Metrics;
using Hanys.Web.Components.Pages;
using Hanys.Web.Realtime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using static Hanys.IntegrationTests.Components.ComponentTestData;

namespace Hanys.IntegrationTests.Components;

public sealed class DashboardTests : BunitContext
{
    private readonly FakeLiveMonitoringUpdates _live = new();
    private readonly FakeTimeProvider _time = new(Now);

    public DashboardTests()
    {
        Services.AddSingleton<ILiveMonitoringUpdates>(_live);
        Services.AddSingleton<TimeProvider>(_time);
        Services.AddScoped<IMetricQueries>(_ => new FakeMetricQueries());
    }

    private string Text(IRenderedComponent<Dashboard> page, string selector) => page.Find(selector).TextContent.Trim();

    [Fact]
    public void Shows_a_loading_state_before_the_first_metrics()
    {
        var page = Render<Dashboard>();

        Assert.Contains("Collecting the first metrics", page.Find(".dash-state").TextContent);
        Assert.Equal("Waiting for data", Text(page, ".live-badge-data"));
    }

    [Fact]
    public void Shows_an_error_state_when_metrics_are_unavailable()
    {
        _live.Current = Empty("Unavailable");

        var page = Render<Dashboard>();

        var error = page.Find(".dash-state.is-error");
        Assert.Equal("alert", error.GetAttribute("role"));
        Assert.Contains("unavailable right now", error.TextContent);
        Assert.Equal("Metrics unavailable", Text(page, ".live-badge-data"));
    }

    [Fact]
    public void Shows_cpu_memory_disk_and_uptime()
    {
        _live.Current = Healthy(cpu: 42.5);

        var page = Render<Dashboard>();

        var values = page.FindAll(".usage-value").Select(value => value.TextContent.Trim()).ToList();
        Assert.Equal(["43%", "25%", "20%", "3d 4h"], values); // 42.5 rounds away from zero.
        Assert.Contains("4.0 GiB of 16.0 GiB", page.Markup);
        Assert.Equal("Live", Text(page, ".live-badge-data"));
    }

    [Fact]
    public void Updates_live_when_new_metrics_arrive()
    {
        _live.Current = Healthy(cpu: 10);
        var page = Render<Dashboard>();

        page.InvokeAsync(() => _live.PublishAsync(Healthy(cpu: 88)));

        page.WaitForAssertion(() => Assert.Equal("88%", page.FindAll(".usage-value")[0].TextContent.Trim()));
        Assert.Contains("usage-warning", page.FindAll(".usage-tile")[0].ClassName); // 88% crosses the 70% line.
    }

    [Fact]
    public void Shows_how_old_stale_data_is()
    {
        _live.Current = Healthy() with { Status = "Degraded", IsStale = true, DataAsOfUtc = Now.AddMinutes(-3) };

        var page = Render<Dashboard>();

        Assert.Contains("last known values from 3 min ago", page.Find(".dash-stale").TextContent);
        Assert.Equal("Delayed", Text(page, ".live-badge-data"));
    }

    [Fact]
    public void The_updated_time_keeps_counting_between_updates()
    {
        _live.Current = Healthy();
        var page = Render<Dashboard>();
        Assert.Equal("Updated just now", Text(page, ".dash-updated"));

        _time.Advance(TimeSpan.FromSeconds(40)); // The page's 5 s clock re-renders it.

        page.WaitForAssertion(() => Assert.Equal("Updated 40 s ago", Text(page, ".dash-updated")));
    }

    [Fact]
    public async Task Leaving_the_page_unsubscribes()
    {
        _live.Current = Healthy();
        Render<Dashboard>();
        Assert.Equal(1, _live.SubscriberCount);

        await DisposeComponentsAsync();

        Assert.Equal(0, _live.SubscriberCount);
    }

    [Fact]
    public void Lists_containers_with_their_health()
    {
        _live.Current = Healthy(10,
            Container("hanys-web"),
            Container("hanys-db", "Unhealthy"),
            Container("hanys-worker", "NoHealthCheck"),
            Container("hanys-old", "Healthy", running: false));

        var page = Render<Dashboard>();

        var badges = page.FindAll(".health-badge").Select(badge => badge.TextContent).ToList();
        Assert.Equal(["Healthy", "Unhealthy", "Running", "Stopped"], badges);
        Assert.Equal("3 / 4 running", Text(page, ".dash-count"));
        Assert.Contains("is-stopped", page.FindAll(".container-table tbody tr")[3].ClassName);
    }

    [Fact]
    public void Says_so_when_no_containers_are_published()
    {
        _live.Current = Healthy();

        var page = Render<Dashboard>();

        Assert.Contains("No containers are published", page.Find(".dash-empty").TextContent);
    }
}
