using Hanys.Application.Features.Metrics;
using Hanys.Application.Interfaces.Persistence;
using Hanys.Domain.Entities;
using Hanys.Domain.Enums;
using Hanys.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;

namespace Hanys.IntegrationTests.Persistence;

[Collection(PostgresCollection.Name)]
public sealed class RepositoryTests(PostgresFixture postgres) : IAsyncLifetime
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
    public async Task Projects_can_be_added_found_updated_and_removed()
    {
        var project = TestData.Project();
        var (repository, unitOfWork) = Resolve<IProjectRepository>();
        repository.Add(project);
        await unitOfWork.SaveChangesAsync();

        var (reader, readerUnitOfWork) = Resolve<IProjectRepository>();
        Assert.True(await reader.SlugExistsAsync(project.Slug));
        var loaded = await reader.GetBySlugAsync(project.Slug);
        Assert.NotNull(loaded);
        Assert.Equal(project.RepositoryUrl, loaded.RepositoryUrl);

        loaded.UpdateDetails("Hanys v2", loaded.Slug, "Updated.", null, 3, DateTimeOffset.UtcNow);
        await readerUnitOfWork.SaveChangesAsync();

        var (verifier, verifierUnitOfWork) = Resolve<IProjectRepository>();
        var updated = await verifier.GetByIdAsync(project.Id);
        Assert.NotNull(updated);
        Assert.Equal("Hanys v2", updated.Name);
        Assert.Null(updated.RepositoryUrl);

        verifier.Remove(updated);
        await verifierUnitOfWork.SaveChangesAsync();
        Assert.False(await Resolve<IProjectRepository>().Repository.SlugExistsAsync(project.Slug));
    }

    [Fact]
    public async Task Project_list_is_ordered_by_display_order_then_name()
    {
        var marker = Guid.NewGuid().ToString("N");
        var (repository, unitOfWork) = Resolve<IProjectRepository>();
        repository.Add(TestData.Project(displayOrder: 2, name: $"b-{marker}"));
        repository.Add(TestData.Project(displayOrder: 1, name: $"z-{marker}"));
        repository.Add(TestData.Project(displayOrder: 2, name: $"a-{marker}"));
        await unitOfWork.SaveChangesAsync();

        var names = (await Resolve<IProjectRepository>().Repository.ListAsync())
            .Select(project => project.Name)
            .Where(name => name.EndsWith(marker, StringComparison.Ordinal))
            .ToList();

        Assert.Equal([$"z-{marker}", $"a-{marker}", $"b-{marker}"], names);
    }

    [Fact]
    public async Task Service_node_is_loaded_with_parent_and_children()
    {
        var host = TestData.Node("host");
        var container = TestData.Node("container");
        container.AttachTo(host);

        var (repository, unitOfWork) = Resolve<IServiceNodeRepository>();
        repository.Add(host);
        repository.Add(container);
        await unitOfWork.SaveChangesAsync();

        var (reader, _) = Resolve<IServiceNodeRepository>();
        var loadedHost = await reader.GetBySlugAsync(host.Slug);
        var loadedContainer = await reader.GetByIdAsync(container.Id);

        Assert.NotNull(loadedHost);
        Assert.Equal(container.Id, Assert.Single(loadedHost.Children).Id);
        Assert.NotNull(loadedContainer);
        Assert.Equal(host.Id, loadedContainer.Parent?.Id);
    }

    [Fact]
    public async Task Service_node_status_change_is_persisted()
    {
        var node = TestData.Node("status");
        var (repository, unitOfWork) = Resolve<IServiceNodeRepository>();
        repository.Add(node);
        await unitOfWork.SaveChangesAsync();

        var (reader, readerUnitOfWork) = Resolve<IServiceNodeRepository>();
        var loaded = await reader.GetByIdAsync(node.Id);
        Assert.True(loaded!.ChangeStatus(ServiceStatus.Degraded));
        await readerUnitOfWork.SaveChangesAsync();

        var verified = await Resolve<IServiceNodeRepository>().Repository.GetByIdAsync(node.Id);
        Assert.Equal(ServiceStatus.Degraded, verified!.Status);
    }

    [Fact]
    public async Task Metrics_support_latest_and_half_open_range_queries()
    {
        var node = await AddNodeAsync("metrics");
        var start = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

        var (repository, unitOfWork) = Resolve<IServerMetricRepository>();
        repository.AddRange(Enumerable.Range(0, 4).Select(i => TestData.Metric(node.Id, start.AddMinutes(i), cpu: i)));
        await unitOfWork.SaveChangesAsync();

        var (reader, _) = Resolve<IServerMetricRepository>();
        var latest = await reader.GetLatestAsync(node.Id);
        var range = await reader.GetRangeAsync(node.Id, start.AddMinutes(1), start.AddMinutes(3));

        Assert.Equal(start.AddMinutes(3), latest?.RecordedAtUtc);
        Assert.Equal([start.AddMinutes(1), start.AddMinutes(2)], range.Select(metric => metric.RecordedAtUtc));
    }

    [Fact]
    public async Task Retention_purge_deletes_only_expired_metrics_in_batches()
    {
        var node = await AddNodeAsync("retention");
        // PostgreSQL stores microseconds; truncate so the round-tripped value compares equal.
        var now = DateTimeOffset.UnixEpoch.AddSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());

        var (repository, unitOfWork) = Resolve<IServerMetricRepository>();
        repository.AddRange(Enumerable.Range(1, 5).Select(i => TestData.Metric(node.Id, now.AddDays(-40).AddMinutes(i))));
        repository.Add(TestData.Metric(node.Id, now.AddDays(-1)));
        await unitOfWork.SaveChangesAsync();

        // Batch size 2 forces several delete statements.
        var retention = new MetricRetentionService(
            Resolve<IServerMetricRepository>().Repository,
            Microsoft.Extensions.Options.Options.Create(new MetricRetentionOptions { RawRetention = TimeSpan.FromDays(30), BatchSize = 2 }),
            TimeProvider.System);

        var deleted = await retention.PurgeExpiredAsync();

        Assert.True(deleted >= 5);
        var remaining = await Resolve<IServerMetricRepository>().Repository
            .GetRangeAsync(node.Id, now.AddDays(-60), now.AddDays(1));
        Assert.Equal(now.AddDays(-1), Assert.Single(remaining).RecordedAtUtc);
    }

    private async Task<ServiceNode> AddNodeAsync(string name)
    {
        var node = TestData.Node(name);
        var (repository, unitOfWork) = Resolve<IServiceNodeRepository>();
        repository.Add(node);
        await unitOfWork.SaveChangesAsync();
        return node;
    }

    /// <summary>Resolves a repository and the unit of work from a fresh scope, like one request would.</summary>
    private (TRepository Repository, IUnitOfWork UnitOfWork) Resolve<TRepository>()
        where TRepository : notnull
    {
        var scope = _services.CreateAsyncScope();
        _scopes.Add(scope);
        return (scope.ServiceProvider.GetRequiredService<TRepository>(),
            scope.ServiceProvider.GetRequiredService<IUnitOfWork>());
    }
}
