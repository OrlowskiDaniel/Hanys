using Hanys.Domain.Common;
using Hanys.Domain.Entities;
using Hanys.Domain.Enums;
using Hanys.Domain.ValueObjects;

namespace Hanys.UnitTests.Domain;

public sealed class ProjectTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Create_trims_text_and_sets_timestamps()
    {
        var project = Project.Create("  Hanys ", Slug.Create("hanys"), " Summary ", null, 0, Now);

        Assert.NotEqual(Guid.Empty, project.Id);
        Assert.Equal("Hanys", project.Name);
        Assert.Equal("Summary", project.Summary);
        Assert.Equal(Now, project.CreatedAtUtc);
        Assert.Equal(Now, project.UpdatedAtUtc);
    }

    [Fact]
    public void Timestamps_are_normalized_to_utc()
    {
        var local = new DateTimeOffset(2026, 11, 28, 13, 0, 0, TimeSpan.FromHours(1));

        var project = Project.Create("Hanys", Slug.Create("hanys"), "Summary", null, 0, local);

        Assert.Equal(TimeSpan.Zero, project.CreatedAtUtc.Offset);
        Assert.Equal(Now, project.CreatedAtUtc);
    }

    [Theory]
    [InlineData("", "Summary")]
    [InlineData("Hanys", "  ")]
    public void Create_requires_name_and_summary(string name, string summary) =>
        Assert.Throws<DomainValidationException>(() =>
            Project.Create(name, Slug.Create("hanys"), summary, null, 0, Now));

    [Fact]
    public void Create_rejects_overlong_name() =>
        Assert.Throws<DomainValidationException>(() =>
            Project.Create(new string('x', Project.NameMaxLength + 1), Slug.Create("hanys"), "Summary", null, 0, Now));

    [Theory]
    [InlineData("ftp://example.com/repo")]
    [InlineData("file:///c:/repo")]
    public void Create_rejects_non_http_repository_urls(string url) =>
        Assert.Throws<DomainValidationException>(() =>
            Project.Create("Hanys", Slug.Create("hanys"), "Summary", new Uri(url), 0, Now));

    [Fact]
    public void Create_rejects_relative_repository_url() =>
        Assert.Throws<DomainValidationException>(() =>
            Project.Create("Hanys", Slug.Create("hanys"), "Summary", new Uri("/repo", UriKind.Relative), 0, Now));

    [Fact]
    public void Create_rejects_negative_display_order() =>
        Assert.Throws<DomainValidationException>(() =>
            Project.Create("Hanys", Slug.Create("hanys"), "Summary", null, -1, Now));

    [Fact]
    public void UpdateDetails_changes_fields_and_updated_timestamp_only()
    {
        var project = Project.Create("Hanys", Slug.Create("hanys"), "Summary", null, 0, Now);
        var later = Now.AddHours(1);

        project.UpdateDetails("Hanys 2", Slug.Create("hanys-2"), "New", new Uri("https://example.com"), 5, later);

        Assert.Equal("Hanys 2", project.Name);
        Assert.Equal(Slug.Create("hanys-2"), project.Slug);
        Assert.Equal(5, project.DisplayOrder);
        Assert.Equal(Now, project.CreatedAtUtc);
        Assert.Equal(later, project.UpdatedAtUtc);
    }

    [Fact]
    public void UpdateDetails_cannot_predate_creation()
    {
        var project = Project.Create("Hanys", Slug.Create("hanys"), "Summary", null, 0, Now);

        Assert.Throws<DomainValidationException>(() =>
            project.UpdateDetails("Hanys", project.Slug, "Summary", null, 0, Now.AddSeconds(-1)));
    }

    [Fact]
    public void Default_timestamp_is_rejected() =>
        Assert.Throws<DomainValidationException>(() =>
            Project.Create("Hanys", Slug.Create("hanys"), "Summary", null, 0, default));
}

public sealed class ServiceNodeTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    private static ServiceNode Node(string slug) => ServiceNode.Create(slug, Slug.Create(slug), null, Now);

    [Fact]
    public void Create_starts_with_unknown_status_and_no_parent()
    {
        var node = ServiceNode.Create("Home server", Slug.Create("home-server"), "  ", Now);

        Assert.Equal(ServiceStatus.Unknown, node.Status);
        Assert.Null(node.Description);
        Assert.Null(node.ParentId);
        Assert.Empty(node.Children);
    }

    [Fact]
    public void ChangeStatus_reports_whether_status_changed()
    {
        var node = Node("node");

        Assert.True(node.ChangeStatus(ServiceStatus.Healthy));
        Assert.False(node.ChangeStatus(ServiceStatus.Healthy));
        Assert.Equal(ServiceStatus.Healthy, node.Status);
    }

    [Fact]
    public void ChangeStatus_rejects_undefined_values() =>
        Assert.Throws<DomainValidationException>(() => Node("node").ChangeStatus((ServiceStatus)99));

    [Fact]
    public void AttachTo_links_both_sides()
    {
        var host = Node("host");
        var container = Node("container");

        container.AttachTo(host);

        Assert.Same(host, container.Parent);
        Assert.Equal(host.Id, container.ParentId);
        Assert.Contains(container, host.Children);
    }

    [Fact]
    public void AttachTo_moves_node_between_parents()
    {
        var first = Node("first");
        var second = Node("second");
        var child = Node("child");

        child.AttachTo(first);
        child.AttachTo(second);

        Assert.Empty(first.Children);
        Assert.Contains(child, second.Children);
    }

    [Fact]
    public void AttachTo_rejects_self() =>
        Assert.Throws<DomainValidationException>(() =>
        {
            var node = Node("node");
            node.AttachTo(node);
        });

    [Fact]
    public void AttachTo_rejects_cycles()
    {
        var grandparent = Node("grandparent");
        var parent = Node("parent");
        var child = Node("child");
        parent.AttachTo(grandparent);
        child.AttachTo(parent);

        Assert.Throws<DomainValidationException>(() => grandparent.AttachTo(child));
    }

    [Fact]
    public void AttachTo_refuses_when_ancestor_chain_is_incomplete()
    {
        // Simulates a node loaded from the database with ParentId set but Parent not loaded.
        var grandparent = Node("grandparent");
        var parent = Node("parent");
        parent.AttachTo(grandparent);
        typeof(ServiceNode).GetProperty(nameof(ServiceNode.Parent))!.SetValue(parent, null);

        Assert.Throws<InvalidOperationException>(() => Node("child").AttachTo(parent));
    }

    [Fact]
    public void DetachFromParent_unlinks_both_sides()
    {
        var host = Node("host");
        var container = Node("container");
        container.AttachTo(host);

        container.DetachFromParent();

        Assert.Null(container.Parent);
        Assert.Null(container.ParentId);
        Assert.Empty(host.Children);
    }
}

public sealed class ServerMetricTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Record_captures_snapshot()
    {
        var nodeId = Guid.NewGuid();
        var memory = ResourceUsage.Create(1, 2);

        var metric = ServerMetric.Record(nodeId, Now, Percentage.Create(5), memory, ResourceUsage.Create(3, 4), TimeSpan.FromMinutes(1));

        Assert.Equal(nodeId, metric.ServiceNodeId);
        Assert.Equal(Now, metric.RecordedAtUtc);
        Assert.Equal(memory, metric.Memory);
    }

    [Fact]
    public void Record_truncates_uptime_to_whole_seconds()
    {
        var metric = ServerMetric.Record(Guid.NewGuid(), Now, Percentage.Zero, ResourceUsage.Create(0, 0), ResourceUsage.Create(0, 0), TimeSpan.FromMilliseconds(1500));

        Assert.Equal(TimeSpan.FromSeconds(1), metric.Uptime);
    }

    [Fact]
    public void Record_requires_a_node() =>
        Assert.Throws<DomainValidationException>(() =>
            ServerMetric.Record(Guid.Empty, Now, Percentage.Zero, ResourceUsage.Create(0, 0), ResourceUsage.Create(0, 0), TimeSpan.Zero));

    [Fact]
    public void Record_rejects_negative_uptime() =>
        Assert.Throws<DomainValidationException>(() =>
            ServerMetric.Record(Guid.NewGuid(), Now, Percentage.Zero, ResourceUsage.Create(0, 0), ResourceUsage.Create(0, 0), TimeSpan.FromSeconds(-1)));
}
