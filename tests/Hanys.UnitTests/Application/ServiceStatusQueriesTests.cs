using Hanys.Application.Common;
using Hanys.Application.Features.ServiceNodes;
using Hanys.Contracts.Responses;
using Hanys.Domain.Entities;
using Hanys.Domain.ValueObjects;
using DomainStatus = Hanys.Domain.Enums.ServiceStatus;

namespace Hanys.UnitTests.Application;

public sealed class ServiceStatusQueriesTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    private readonly InMemoryServiceNodeRepository _nodes = new();
    private readonly ServiceStatusQueries _queries;

    public ServiceStatusQueriesTests() => _queries = new ServiceStatusQueries(_nodes);

    private ServiceNode AddNode(string slug, DomainStatus status, ServiceNode? parent = null)
    {
        var node = ServiceNode.Create(slug, Slug.Create(slug), null, Now);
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

        Assert.Equal(new ServiceNodeResponse("app", "app", null, "Healthy", "host"), result.Value);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("../etc/passwd")]
    public async Task Get_by_unknown_or_malformed_slug_is_not_found(string slug) =>
        Assert.Equal("service_node.not_found", (await _queries.GetBySlugAsync(slug)).Error!.Code);
}
