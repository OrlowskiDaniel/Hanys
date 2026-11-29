using Hanys.Application.Common;
using Hanys.Application.Features.ServiceNodes;
using Hanys.Contracts.Responses;
using Hanys.Domain.Entities;
using Hanys.Contracts.Requests;
using Hanys.Domain.Enums;
using Hanys.Domain.ValueObjects;
using Microsoft.Extensions.Time.Testing;
using DomainStatus = Hanys.Domain.Enums.ServiceStatus;

namespace Hanys.UnitTests.Application;

public sealed class ServiceStatusQueriesTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    private readonly InMemoryServiceNodeRepository _nodes = new();
    private readonly InMemoryServiceStatusChangeRepository _history = new();
    private readonly FakeTimeProvider _time = new(Now);
    private readonly ServiceStatusQueries _queries;

    public ServiceStatusQueriesTests() => _queries = new ServiceStatusQueries(_nodes, _history, _time);

    private ServiceNode AddNode(string slug, DomainStatus status, ServiceNode? parent = null, bool isPublic = true)
    {
        var node = ServiceNode.Create(slug, Slug.Create(slug), null, Now, ServiceNodeKind.Service, isPublic);
        node.ChangeStatus(status);
        if (parent is not null)
        {
            node.AttachTo(parent);
        }

        _nodes.Add(node);
        return node;
    }

    [Fact]
    public async Task Overview_counts_statuses_and_exposes_parent_slugs_not_ids()
    {
        var host = AddNode("host", DomainStatus.Healthy);
        AddNode("app", DomainStatus.Degraded, host);
        AddNode("db", DomainStatus.Unavailable, host);

        var overview = await _queries.GetOverviewAsync();

        Assert.Equal(new ServiceStatusCounts(3, 1, 1, 1, 0), overview.Counts);
        Assert.Equal("Degraded", overview.OverallStatus);
        Assert.Equal(["app", "db", "host"], overview.Services.Select(service => service.Slug));
        Assert.All(overview.Services.Where(service => service.Slug != "host"),
            service => Assert.Equal("host", service.ParentSlug));
    }

    [Fact]
    public async Task Overview_of_empty_homelab_is_unknown()
    {
        var overview = await _queries.GetOverviewAsync();

        Assert.Equal("Unknown", overview.OverallStatus);
        Assert.Empty(overview.Services);
    }

    [Theory]
    [InlineData(new[] { DomainStatus.Healthy, DomainStatus.Healthy }, DomainStatus.Healthy)]
    [InlineData(new[] { DomainStatus.Unavailable, DomainStatus.Unavailable }, DomainStatus.Unavailable)]
    [InlineData(new[] { DomainStatus.Unknown, DomainStatus.Unknown }, DomainStatus.Unknown)]
    [InlineData(new[] { DomainStatus.Healthy, DomainStatus.Unknown }, DomainStatus.Degraded)]
    [InlineData(new[] { DomainStatus.Healthy, DomainStatus.Unavailable }, DomainStatus.Degraded)]
    [InlineData(new[] { DomainStatus.Degraded }, DomainStatus.Degraded)]
    public void Rollup_combines_node_statuses(DomainStatus[] statuses, DomainStatus expected)
    {
        var counts = new ServiceStatusCounts(
            statuses.Length,
            statuses.Count(s => s == DomainStatus.Healthy),
            statuses.Count(s => s == DomainStatus.Degraded),
            statuses.Count(s => s == DomainStatus.Unavailable),
            statuses.Count(s => s == DomainStatus.Unknown));

        Assert.Equal(expected, ServiceStatusQueries.Rollup(counts));
    }

    [Fact]
    public async Task Get_by_slug_returns_the_node()
    {
        var host = AddNode("host", DomainStatus.Healthy);
        AddNode("app", DomainStatus.Healthy, host);

        var result = await _queries.GetBySlugAsync("App");

        Assert.Equal(new ServiceNodeResponse("app", "app", null, "Healthy", "host", "Service"), result.Value);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("../etc/passwd")]
    public async Task Get_by_unknown_or_malformed_slug_is_not_found(string slug) =>
        Assert.Equal("service_node.not_found", (await _queries.GetBySlugAsync(slug)).Error!.Code);

    // ---- Visibility -----------------------------------------------------------------------

    [Fact]
    public async Task Private_nodes_are_left_out_of_the_overview()
    {
        AddNode("public-app", DomainStatus.Healthy);
        AddNode("vaultwarden", DomainStatus.Unavailable, isPublic: false);

        var overview = await _queries.GetOverviewAsync();

        Assert.Equal(["public-app"], overview.Services.Select(service => service.Slug));
        Assert.Equal(1, overview.Counts.Total);
        Assert.Equal("Healthy", overview.OverallStatus); // The private outage doesn't leak through the rollup.
    }

    [Fact]
    public async Task A_private_node_looks_exactly_like_a_missing_one()
    {
        AddNode("vaultwarden", DomainStatus.Healthy, isPublic: false);

        var hidden = await _queries.GetBySlugAsync("vaultwarden");
        var missing = await _queries.GetBySlugAsync("does-not-exist");

        Assert.Equal(missing.Error!.Code, hidden.Error!.Code);
        Assert.Equal(ErrorType.NotFound, hidden.Error.Type);
    }

    [Fact]
    public async Task A_private_parent_is_never_named()
    {
        var privateHost = AddNode("secret-host", DomainStatus.Healthy, isPublic: false);
        AddNode("app", DomainStatus.Healthy, privateHost);

        Assert.Null((await _queries.GetBySlugAsync("app")).Value.ParentSlug);
        Assert.Null(Assert.Single((await _queries.GetOverviewAsync()).Services).ParentSlug);
    }

    // ---- History and availability ----------------------------------------------------------

    [Fact]
    public async Task History_reports_transitions_and_time_weighted_availability()
    {
        var node = AddNode("app", DomainStatus.Unknown);
        // Healthy from -24h, down for 1h (-10h to -9h), healthy again.
        _history.Record(node, DomainStatus.Healthy, Now.AddHours(-30), "ok");
        _history.Record(node, DomainStatus.Unavailable, Now.AddHours(-10), "timeout");
        _history.Record(node, DomainStatus.Healthy, Now.AddHours(-9), "ok");

        var history = (await _queries.GetHistoryAsync("app", new ServiceHistoryRequest())).Value;

        Assert.Equal("Healthy", history.StatusAtStart);
        Assert.Equal(["Unavailable", "Healthy"], history.Changes.Select(change => change.To));
        Assert.Equal("timeout", history.Changes[0].Reason);
        Assert.Equal(3600, history.DownSeconds);
        Assert.Equal(Math.Round(23.0 / 24 * 100, 3), history.AvailabilityPercent);
    }

    [Fact]
    public async Task Time_before_monitoring_started_is_unknown_not_down()
    {
        var node = AddNode("new-app", DomainStatus.Unknown);
        _history.Record(node, DomainStatus.Healthy, Now.AddHours(-6), "ok");

        var history = (await _queries.GetHistoryAsync("new-app", new ServiceHistoryRequest())).Value;

        Assert.Equal(100, history.AvailabilityPercent);
        Assert.Equal(18 * 3600, history.UnknownSeconds);
    }

    [Fact]
    public async Task History_of_a_private_node_is_not_found()
    {
        AddNode("vaultwarden", DomainStatus.Healthy, isPublic: false);

        Assert.Equal(ErrorType.NotFound, (await _queries.GetHistoryAsync("vaultwarden", new ServiceHistoryRequest())).Error!.Type);
    }

    [Theory]
    [InlineData(-1, 0, "from")]   // From after To
    [InlineData(-31 * 24, 0, "to")] // Longer than 30 days
    public async Task History_windows_are_validated(int fromHours, int toHours, string field)
    {
        AddNode("app", DomainStatus.Healthy);

        var result = await _queries.GetHistoryAsync("app",
            new ServiceHistoryRequest(fromHours == -1 ? Now : Now.AddHours(fromHours), toHours == 0 && fromHours == -1 ? Now.AddHours(-1) : Now));

        Assert.Equal([field], result.Error!.Fields!.Keys);
    }
}
