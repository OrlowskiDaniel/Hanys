using Hanys.Domain.Enums;
using Hanys.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Hanys.IntegrationTests.Persistence;

/// <summary>Schema-level behaviour: migrations, relationships and constraints.</summary>
[Collection(PostgresCollection.Name)]
public sealed class DatabaseTests(PostgresFixture postgres) : IAsyncLifetime
{
    private ServiceProvider _services = null!;
    private readonly List<AsyncServiceScope> _scopes = [];

    public async Task InitializeAsync()
    {
        _services = postgres.CreateServices();
        await _services.InitializeDatabaseAsync();
    }

    public async Task DisposeAsync()
    {
        foreach (var scope in _scopes)
        {
            await scope.DisposeAsync();
        }

        await _services.DisposeAsync();
    }

    [Fact]
    public async Task Initialization_applies_all_migrations_and_database_is_reachable()
    {
        var db = CreateDbContext();

        Assert.True(await db.Database.CanConnectAsync());
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.NotEmpty(await db.Database.GetAppliedMigrationsAsync());
    }

    [Fact]
    public async Task Initialization_is_idempotent()
    {
        await _services.InitializeDatabaseAsync();

        Assert.Empty(await CreateDbContext().Database.GetPendingMigrationsAsync());
    }

    [Fact]
    public async Task Value_objects_round_trip()
    {
        var now = DateTimeOffset.UtcNow;
        var node = TestData.Node("round-trip", now);
        node.ChangeStatus(ServiceStatus.Healthy);
        var metric = TestData.Metric(node.Id, now, cpu: 42.5, uptime: TimeSpan.FromMilliseconds(1500));

        var db = CreateDbContext();
        db.ServiceNodes.Add(node);
        db.ServerMetrics.Add(metric);
        await db.SaveChangesAsync();

        var reader = CreateDbContext();
        var loadedNode = await reader.ServiceNodes.SingleAsync(n => n.Id == node.Id);
        var loadedMetric = await reader.ServerMetrics.SingleAsync(m => m.Id == metric.Id);

        Assert.Equal(node.Slug, loadedNode.Slug);
        Assert.Equal(ServiceStatus.Healthy, loadedNode.Status);
        Assert.Equal(metric.CpuUsage, loadedMetric.CpuUsage);
        Assert.Equal(metric.Memory, loadedMetric.Memory);
        Assert.Equal(metric.Disk, loadedMetric.Disk);
        Assert.Equal(metric.Uptime, loadedMetric.Uptime);
    }

    [Fact]
    public async Task Deleting_a_node_cascades_to_its_metrics()
    {
        var now = DateTimeOffset.UtcNow;
        var node = TestData.Node("cascade", now);

        var db = CreateDbContext();
        db.ServiceNodes.Add(node);
        db.ServerMetrics.AddRange(TestData.Metric(node.Id, now), TestData.Metric(node.Id, now.AddSeconds(15)));
        await db.SaveChangesAsync();

        var deleter = CreateDbContext();
        await deleter.ServiceNodes.Where(n => n.Id == node.Id).ExecuteDeleteAsync();
        Assert.False(await deleter.ServerMetrics.AnyAsync(metric => metric.ServiceNodeId == node.Id));
    }

    [Fact]
    public async Task Deleting_a_parent_with_children_is_rejected()
    {
        var parent = TestData.Node("parent");
        var child = TestData.Node("child");
        child.AttachTo(parent);

        var db = CreateDbContext();
        db.ServiceNodes.AddRange(parent, child);
        await db.SaveChangesAsync();

        var deleter = CreateDbContext();
        var exception = await Assert.ThrowsAsync<PostgresException>(() =>
            deleter.ServiceNodes.Where(n => n.Id == parent.Id).ExecuteDeleteAsync());
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, exception.SqlState);
    }

    [Fact]
    public async Task Project_slug_must_be_unique()
    {
        var slug = TestData.UniqueSlug("project");

        var db = CreateDbContext();
        db.Projects.AddRange(TestData.Project(slug), TestData.Project(slug));

        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        var postgresException = Assert.IsType<PostgresException>(exception.InnerException);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, postgresException.SqlState);
    }

    [Fact]
    public async Task Metric_check_constraints_back_up_domain_validation()
    {
        // The domain already rejects this; the constraint protects against raw SQL writes.
        var node = TestData.Node("constraint");
        var db = CreateDbContext();
        db.ServiceNodes.Add(node);
        await db.SaveChangesAsync();

        var exception = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlAsync($"""
            INSERT INTO server_metrics (service_node_id, recorded_at_utc, cpu_usage_percent,
                memory_used_bytes, memory_total_bytes, disk_used_bytes, disk_total_bytes, uptime_seconds)
            VALUES ({node.Id}, {DateTimeOffset.UtcNow}, 150, 0, 0, 0, 0, 0)
            """));
        Assert.Equal(PostgresErrorCodes.CheckViolation, exception.SqlState);
    }

    private ApplicationDbContext CreateDbContext()
    {
        var scope = _services.CreateAsyncScope();
        _scopes.Add(scope);
        return scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    }
}
