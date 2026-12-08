using Hanys.Application.Common;
using Hanys.Application.Features.Metrics;
using Hanys.Application.Features.Projects;
using Hanys.Contracts.Requests;
using Hanys.Application.Interfaces.Persistence;
using Hanys.Domain.Common;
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
    public async Task Service_nodes_can_be_added_found_by_slug_and_removed()
    {
        var node = TestData.Node("gateway");
        var (repository, unitOfWork) = Resolve<IServiceNodeRepository>();
        Assert.False(await repository.SlugExistsAsync(node.Slug));
        repository.Add(node);
        await unitOfWork.SaveChangesAsync();

        var (reader, readerUnitOfWork) = Resolve<IServiceNodeRepository>();
        Assert.True(await reader.SlugExistsAsync(node.Slug));
        Assert.Equal(node.Id, await reader.FindIdBySlugAsync(node.Slug));
        var loaded = await reader.GetBySlugAsync(node.Slug);
        Assert.NotNull(loaded);

        reader.Remove(loaded);
        await readerUnitOfWork.SaveChangesAsync();

        var (verifier, _) = Resolve<IServiceNodeRepository>();
        Assert.False(await verifier.SlugExistsAsync(node.Slug));
        Assert.Null(await verifier.FindIdBySlugAsync(node.Slug));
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
    public async Task Unit_of_work_translates_unique_violations()
    {
        var slug = TestData.UniqueSlug("duplicate");
        var (repository, unitOfWork) = Resolve<IProjectRepository>();
        repository.Add(TestData.Project(slug));
        repository.Add(TestData.Project(slug));

        var exception = await Assert.ThrowsAsync<UniqueConstraintViolationException>(() => unitOfWork.SaveChangesAsync());
        Assert.Equal("ix_projects_slug", exception.ConstraintName);
    }

    [Fact]
    public async Task Project_service_returns_conflict_for_duplicate_slug_end_to_end()
    {
        var slug = $"e2e-{Guid.NewGuid():N}";
        var request = new CreateProjectRequest("Hanys", slug, "Summary.", null, 0);

        var first = await Resolve<IProjectService>().Repository.CreateAsync(request);
        var second = await Resolve<IProjectService>().Repository.CreateAsync(request);

        Assert.True(first.IsSuccess);
        Assert.Equal(ErrorType.Conflict, second.Error!.Type);
    }

    [Fact]
    public async Task Find_id_by_slug_returns_id_or_null()
    {
        var node = await AddNodeAsync("lookup");
        var (repository, _) = Resolve<IServiceNodeRepository>();

        Assert.Equal(node.Id, await repository.FindIdBySlugAsync(node.Slug));
        Assert.Null(await repository.FindIdBySlugAsync(TestData.UniqueSlug("missing")));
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
    public async Task Reparenting_a_root_under_a_deep_descendant_is_rejected()
    {
        // Persisted chain root -> n1 -> n2 -> n3 -> leaf. It is deep enough that loading the
        // leaf (with its parent) and the root (with its children) leaves a gap in the middle,
        // unless the repository loads the whole ancestor chain.
        var chain = Enumerable.Range(0, 5).Select(i => TestData.Node($"deep{i}")).ToList();
        for (var i = 1; i < chain.Count; i++)
        {
            chain[i].AttachTo(chain[i - 1]);
        }

        var (repository, unitOfWork) = Resolve<IServiceNodeRepository>();
        chain.ForEach(repository.Add);
        await unitOfWork.SaveChangesAsync();

        // Fresh scope: only what the repository loads is in memory.
        var (reader, _) = Resolve<IServiceNodeRepository>();
        var leaf = await reader.GetByIdAsync(chain[^1].Id);
        var root = await reader.GetByIdAsync(chain[0].Id);

        Assert.Equal(root!.Id, leaf!.Parent?.Parent?.Parent?.Parent?.Id);
        Assert.Throws<DomainValidationException>(() => root.AttachTo(leaf));
    }

    [Fact]
    public async Task Reparenting_within_the_tree_is_persisted()
    {
        var root = TestData.Node("move-root");
        var first = TestData.Node("move-first");
        var second = TestData.Node("move-second");
        first.AttachTo(root);
        second.AttachTo(root);

        var (repository, unitOfWork) = Resolve<IServiceNodeRepository>();
        repository.Add(root);
        repository.Add(first);
        repository.Add(second);
        await unitOfWork.SaveChangesAsync();

        var (mover, moverUnitOfWork) = Resolve<IServiceNodeRepository>();
        var loadedSecond = await mover.GetByIdAsync(second.Id);
        var loadedFirst = await mover.GetByIdAsync(first.Id);
        loadedSecond!.AttachTo(loadedFirst!);
        await moverUnitOfWork.SaveChangesAsync();

        var verified = await Resolve<IServiceNodeRepository>().Repository.GetByIdAsync(second.Id);
        Assert.Equal(first.Id, verified!.ParentId);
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

    [Fact]
    public async Task Delete_recorded_before_never_exceeds_the_batch_size()
    {
        var node = await AddNodeAsync("batch");
        var cutoff = DateTimeOffset.UtcNow.AddYears(-5);

        var (repository, unitOfWork) = Resolve<IServerMetricRepository>();
        repository.AddRange(Enumerable.Range(1, 5).Select(i => TestData.Metric(node.Id, cutoff.AddDays(-i))));
        await unitOfWork.SaveChangesAsync();

        var (deleter, _) = Resolve<IServerMetricRepository>();
        Assert.Equal(2, await deleter.DeleteRecordedBeforeAsync(cutoff, batchSize: 2));
        Assert.Equal(2, await deleter.DeleteRecordedBeforeAsync(cutoff, batchSize: 2));
        Assert.Equal(1, await deleter.DeleteRecordedBeforeAsync(cutoff, batchSize: 2));
        Assert.Equal(0, await deleter.DeleteRecordedBeforeAsync(cutoff, batchSize: 2));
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
    private (TService Repository, IUnitOfWork UnitOfWork) Resolve<TService>()
        where TService : notnull
    {
        var scope = _services.CreateAsyncScope();
        _scopes.Add(scope);
        return (scope.ServiceProvider.GetRequiredService<TService>(),
            scope.ServiceProvider.GetRequiredService<IUnitOfWork>());
    }
}
