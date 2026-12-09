using Bunit;
using Hanys.Application.Common;
using Hanys.Application.Features.Metrics;
using Hanys.Contracts.Responses;
using Hanys.Web.Components.Monitoring;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using static Hanys.IntegrationTests.Components.ComponentTestData;

namespace Hanys.IntegrationTests.Components;

public sealed class HistoryChartTests : BunitContext
{
    private readonly FakeMetricQueries _queries = new();
    private readonly FakeTimeProvider _time = new(Now);

    public HistoryChartTests()
    {
        Services.AddScoped<IMetricQueries>(_ => _queries);
        Services.AddSingleton<TimeProvider>(_time);
    }

    private IRenderedComponent<HistoryChart> RenderChart() =>
        Render<HistoryChart>(parameters => parameters.Add(chart => chart.Host, "Docker Host"));

    [Fact]
    public void Draws_cpu_memory_and_disk_lines_for_the_last_hour()
    {
        _queries.Returns(Point(Now.AddMinutes(-30), 10), Point(Now.AddMinutes(-15), 50), Point(Now.AddMinutes(-1), 90));

        var chart = RenderChart();

        chart.WaitForAssertion(() => Assert.Equal(3, chart.FindAll("polyline").Count));
        Assert.All(chart.FindAll("polyline"), line => Assert.Equal(3, line.GetAttribute("points")!.Split(' ').Length));
        var (slug, request) = Assert.Single(_queries.Calls);
        Assert.Equal("docker-host", slug); // Host name turned into the node's slug.
        Assert.Equal(TimeSpan.FromHours(1), request.To - request.From);
        Assert.Contains("CPU 90%", chart.Find(".history-legend").TextContent);
        Assert.Contains("Average CPU 50%", chart.Find("svg").GetAttribute("aria-label"));
    }

    [Fact]
    public void Picking_a_range_reloads_that_window()
    {
        var chart = RenderChart();
        chart.WaitForAssertion(() => Assert.Single(_queries.Calls));

        chart.FindAll(".range-picker button")[2].Click(); // 24h

        chart.WaitForAssertion(() => Assert.Equal(2, _queries.Calls.Count));
        Assert.Equal(TimeSpan.FromHours(24), _queries.Calls[1].Request.To - _queries.Calls[1].Request.From);
        // Regression: a bool here rendered aria-pressed="" (an HTML boolean attribute), which screen readers ignore.
        Assert.Equal("true", chart.FindAll(".range-picker button")[2].GetAttribute("aria-pressed"));
        Assert.Equal("false", chart.FindAll(".range-picker button")[0].GetAttribute("aria-pressed"));
    }

    [Fact]
    public void Refreshes_every_minute()
    {
        var chart = RenderChart();
        chart.WaitForAssertion(() => Assert.Single(_queries.Calls));

        _time.Advance(TimeSpan.FromMinutes(1));

        chart.WaitForAssertion(() => Assert.Equal(2, _queries.Calls.Count));
    }

    [Fact]
    public void Too_little_history_shows_a_friendly_empty_state()
    {
        _queries.Returns(Point(Now, 5));

        var chart = RenderChart();

        chart.WaitForAssertion(() => Assert.Contains("Not enough history yet", chart.Find(".history-placeholder").TextContent));
    }

    [Fact]
    public void A_failed_query_shows_an_error_and_not_a_crash()
    {
        _queries.History = (_, _) => Task.FromResult<Result<MetricHistoryResponse>>(Error.NotFound("service_node.not_found", "x"));

        var chart = RenderChart();

        chart.WaitForAssertion(() => Assert.Equal("alert", chart.Find(".history-placeholder.is-error").GetAttribute("role")));
    }

    [Fact]
    public void An_unreachable_database_shows_an_error_and_not_a_crash()
    {
        _queries.History = (_, _) => throw new InvalidOperationException("database is down");

        var chart = RenderChart();

        chart.WaitForAssertion(() => Assert.Contains("History is unavailable", chart.Find(".history-placeholder").TextContent));
    }

    [Fact]
    public void A_slow_old_load_cannot_overwrite_a_newer_range()
    {
        // The 1h load hangs; the user switches to 6h, which answers; then the 1h load finishes late.
        var slow = new TaskCompletionSource<Result<MetricHistoryResponse>>();
        _queries.History = (slug, request) => request.To - request.From == TimeSpan.FromHours(1)
            ? slow.Task
            : Task.FromResult(Result<MetricHistoryResponse>.Success(new MetricHistoryResponse(
                slug, request.From!.Value, request.To!.Value, [Point(Now.AddHours(-5), 60), Point(Now, 60)])));
        var chart = RenderChart();

        chart.FindAll(".range-picker button")[1].Click(); // 6h
        chart.WaitForAssertion(() => Assert.Contains("CPU 60%", chart.Find(".history-legend").TextContent));
        slow.SetResult(Result<MetricHistoryResponse>.Success(new MetricHistoryResponse(
            "docker-host", Now, Now, [Point(Now.AddMinutes(-2), 5), Point(Now, 5)])));

        chart.WaitForAssertion(() => Assert.Contains("CPU 60%", chart.Find(".history-legend").TextContent));
    }

    [Fact]
    public void A_day_of_points_is_averaged_down()
    {
        var points = Enumerable.Range(0, 1440).Select(i => Point(Now.AddMinutes(i - 1440), i % 2 == 0 ? 0 : 100)).ToList();

        var reduced = HistoryChart.Downsample(points, HistoryChart.MaxPoints);

        Assert.True(reduced.Count <= HistoryChart.MaxPoints);
        Assert.All(reduced, point => Assert.Equal(50, point.CpuUsagePercent)); // Alternating 0/100 averages to 50.
        Assert.Equal(points[^1].RecordedAtUtc, reduced[^1].RecordedAtUtc);
    }
}
