using Hanys.Domain.Entities;
using Hanys.Domain.Enums;
using Hanys.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Hanys.IntegrationTests.Persistence;

[Collection(PostgresCollection.Name)]
public sealed class DatabaseTests(PostgresFixture postgres) : IAsyncLifetime
{
    private ServiceProvider _services = null!;

    public async Task InitializeAsync()
    {
        _services = postgres.CreateServices();
        await _services.InitializeDatabaseAsync();
    }

    public Task DisposeAsync() => _services.DisposeAsync().AsTask();

    [Fact]
    public async Task Initialization_applies_all_migrations_and_database_is_reachable()
    {
        await using var db = CreateDbContext();

        Assert.True(await db.Database.CanConnectAsync());
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.NotEmpty(await db.Database.GetAppliedMigrationsAsync());
    }

    [Fact]
    public async Task Initialization_is_idempotent()
    {
        await _services.InitializeDatabaseAsync();

        await using var db = CreateDbContext();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }

    [Fact]
    public async Task Service_node_tree_and_metrics_round_trip()
    {
        var now = DateTimeOffset.UtcNow;
        var host = NewNode("host", now);
        var container = NewNode("container", now);
        container.Parent = host;
        container.Metrics.Add(NewMetric(now));

        await using (var db = CreateDbContext())
        {
            db.ServiceNodes.AddRange(host, container);
            await db.SaveChangesAsync();
        }

        await using (var db = CreateDbContext())
        {
            var loaded = await db.ServiceNodes
                .Include(node => node.Children)
                .ThenInclude(child => child.Metrics)
                .SingleAsync(node => node.Id == host.Id);

            var child = Assert.Single(loaded.Children);
            Assert.Equal(container.Id, child.Id);
            Assert.Equal(ServiceStatus.Healthy, child.Status);
            Assert.Single(child.Metrics);
        }
    }

    [Fact]
    public async Task Deleting_a_node_cascades_to_its_metrics()
    {
        var now = DateTimeOffset.UtcNow;
        var node = NewNode("cascade", now);
        node.Metrics.Add(NewMetric(now));
        node.Metrics.Add(NewMetric(now.AddSeconds(15)));

        await using (var db = CreateDbContext())
        {
            db.ServiceNodes.Add(node);
            await db.SaveChangesAsync();
        }

        await using (var db = CreateDbContext())
        {
            await db.ServiceNodes.Where(n => n.Id == node.Id).ExecuteDeleteAsync();
            Assert.False(await db.ServerMetrics.AnyAsync(metric => metric.ServiceNodeId == node.Id));
        }
    }

    [Fact]
    public async Task Deleting_a_parent_with_children_is_rejected()
    {
        var now = DateTimeOffset.UtcNow;
        var parent = NewNode("parent", now);
        var child = NewNode("child", now);
        child.Parent = parent;

        await using (var db = CreateDbContext())
        {
            db.ServiceNodes.AddRange(parent, child);
            await db.SaveChangesAsync();
        }

        await using (var db = CreateDbContext())
        {
            var exception = await Assert.ThrowsAsync<PostgresException>(() =>
                db.ServiceNodes.Where(n => n.Id == parent.Id).ExecuteDeleteAsync());
            Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, exception.SqlState);
        }
    }

    [Fact]
    public async Task Project_slug_must_be_unique()
    {
        var slug = $"project-{Guid.NewGuid():N}";

        await using var db = CreateDbContext();
        db.Projects.AddRange(NewProject(slug), NewProject(slug));

        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        var postgresException = Assert.IsType<PostgresException>(exception.InnerException);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, postgresException.SqlState);
    }

    [Fact]
    public async Task Metric_check_constraints_reject_invalid_values()
    {
        var now = DateTimeOffset.UtcNow;
        var node = NewNode("invalid-metric", now);
        node.Metrics.Add(new ServerMetric { RecordedAtUtc = now, CpuUsagePercent = 150 });

        await using var db = CreateDbContext();
        db.ServiceNodes.Add(node);

        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        var postgresException = Assert.IsType<PostgresException>(exception.InnerException);
        Assert.Equal(PostgresErrorCodes.CheckViolation, postgresException.SqlState);
    }

    private ApplicationDbContext CreateDbContext() =>
        _services.CreateScope().ServiceProvider.GetRequiredService<ApplicationDbContext>();

    private static ServiceNode NewNode(string name, DateTimeOffset now) => new()
    {
        Name = name,
        Slug = $"{name}-{Guid.NewGuid():N}",
        Status = ServiceStatus.Healthy,
        CreatedAtUtc = now
    };

    private static ServerMetric NewMetric(DateTimeOffset recordedAt) => new()
    {
        RecordedAtUtc = recordedAt,
        CpuUsagePercent = 12.5,
        MemoryUsedBytes = 4L * 1024 * 1024 * 1024,
        MemoryTotalBytes = 16L * 1024 * 1024 * 1024,
        DiskUsedBytes = 100L * 1024 * 1024 * 1024,
        DiskTotalBytes = 500L * 1024 * 1024 * 1024,
        UptimeSeconds = 3600
    };

    private static Project NewProject(string slug) => new()
    {
        Name = "Hanys",
        Slug = slug,
        Summary = "Portfolio and homelab dashboard.",
        CreatedAtUtc = DateTimeOffset.UtcNow,
        UpdatedAtUtc = DateTimeOffset.UtcNow
    };
}
