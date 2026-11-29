using Hanys.Domain.Entities;
using Hanys.Domain.Enums;
using Hanys.Domain.Services;
using Hanys.Domain.ValueObjects;

namespace Hanys.UnitTests.Domain;

public sealed class AvailabilityTests
{
    private static readonly DateTimeOffset From = new(2026, 11, 29, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset To = From.AddHours(10);

    private static List<ServiceStatusChange> Changes(params (int Hour, ServiceStatus Status)[] steps)
    {
        var node = ServiceNode.Create("app", Slug.Create("app"), null, From.AddDays(-1));
        return steps.Select(step => node.RecordStatus(step.Status, From.AddHours(step.Hour), "x")!).ToList();
    }

    [Fact]
    public void Outages_are_weighted_by_how_long_they_last()
    {
        // Up 0-4h, down 4-5h, up 5-10h.
        var result = Availability.Calculate(ServiceStatus.Healthy,
            Changes((4, ServiceStatus.Unavailable), (5, ServiceStatus.Healthy)), From, To);

        Assert.Equal(TimeSpan.FromHours(9), result.Up);
        Assert.Equal(TimeSpan.FromHours(1), result.Down);
        Assert.Equal(0.9, result.Ratio);
    }

    [Fact]
    public void Degraded_counts_as_up_because_the_service_answered()
    {
        var result = Availability.Calculate(ServiceStatus.Healthy, Changes((5, ServiceStatus.Degraded)), From, To);

        Assert.Equal(1, result.Ratio);
    }

    [Fact]
    public void Unknown_time_is_excluded_from_the_ratio()
    {
        // Monitoring started at 6h: unknown before, then up 3h, down 1h.
        var result = Availability.Calculate(ServiceStatus.Unknown,
            Changes((6, ServiceStatus.Healthy), (9, ServiceStatus.Unavailable)), From, To);

        Assert.Equal(TimeSpan.FromHours(6), result.Unknown);
        Assert.Equal(0.75, result.Ratio);
    }

    [Fact]
    public void Nothing_known_has_no_ratio() =>
        Assert.Null(Availability.Calculate(ServiceStatus.Unknown, [], From, To).Ratio);

    [Fact]
    public void Changes_outside_the_window_and_unsorted_input_are_handled()
    {
        // Before the window (-3h), inside it (5h), after it (12h); passed in reverse order.
        var changes = Changes((-3, ServiceStatus.Healthy), (5, ServiceStatus.Unavailable), (12, ServiceStatus.Healthy));
        changes.Reverse();

        var result = Availability.Calculate(ServiceStatus.Healthy, changes, From, To);

        Assert.Equal(TimeSpan.FromHours(5), result.Up);
        Assert.Equal(TimeSpan.FromHours(5), result.Down);
    }

    [Fact]
    public void Recording_the_same_status_again_is_not_a_transition()
    {
        var node = ServiceNode.Create("app", Slug.Create("app"), null, From);

        Assert.NotNull(node.RecordStatus(ServiceStatus.Healthy, From, "ok"));
        Assert.Null(node.RecordStatus(ServiceStatus.Healthy, From.AddMinutes(1), "ok"));
    }

    [Fact]
    public void A_transition_remembers_where_it_came_from()
    {
        var node = ServiceNode.Create("app", Slug.Create("app"), null, From);
        node.RecordStatus(ServiceStatus.Healthy, From, "ok");

        var change = node.RecordStatus(ServiceStatus.Unavailable, From.AddMinutes(1), "http_503")!;

        Assert.Equal((ServiceStatus.Healthy, ServiceStatus.Unavailable, "http_503"), (change.FromStatus, change.ToStatus, change.Reason));
    }

    [Fact]
    public void New_nodes_are_private_services_unless_said_otherwise()
    {
        var node = ServiceNode.Create("app", Slug.Create("app"), null, From);

        Assert.Equal(ServiceNodeKind.Service, node.Kind);
        Assert.False(node.IsPublic);
    }
}
