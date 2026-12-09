using Hanys.Application.Interfaces.Identity;
using Hanys.Application.Interfaces.Persistence;
using Hanys.Domain.Entities;
using Hanys.Domain.ValueObjects;

namespace Hanys.UnitTests.Application;

internal sealed class InMemoryProjectRepository : IProjectRepository
{
    public List<Project> Items { get; } = [];

    public Task<Project?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        Task.FromResult(Items.SingleOrDefault(project => project.Id == id));

    public Task<Project?> GetBySlugAsync(Slug slug, CancellationToken cancellationToken = default) =>
        Task.FromResult(Items.SingleOrDefault(project => project.Slug == slug));

    public Task<IReadOnlyList<Project>> ListAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<Project>>(
            Items.OrderBy(project => project.DisplayOrder).ThenBy(project => project.Name).ToList());

    public Task<bool> SlugExistsAsync(Slug slug, CancellationToken cancellationToken = default) =>
        Task.FromResult(Items.Any(project => project.Slug == slug));

    public void Add(Project project) => Items.Add(project);

    public void Remove(Project project) => Items.Remove(project);
}

internal sealed class InMemoryServiceNodeRepository : IServiceNodeRepository
{
    public List<ServiceNode> Items { get; } = [];

    public Task<ServiceNode?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        Task.FromResult(Items.SingleOrDefault(node => node.Id == id));

    public Task<ServiceNode?> GetBySlugAsync(Slug slug, CancellationToken cancellationToken = default) =>
        Task.FromResult(Items.SingleOrDefault(node => node.Slug == slug));

    public Task<Guid?> FindIdBySlugAsync(Slug slug, CancellationToken cancellationToken = default) =>
        Task.FromResult(Items.SingleOrDefault(node => node.Slug == slug)?.Id);

    public Task<IReadOnlyList<ServiceNode>> ListAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ServiceNode>>(Items.OrderBy(node => node.Name).ToList());

    public Task<bool> SlugExistsAsync(Slug slug, CancellationToken cancellationToken = default) =>
        Task.FromResult(Items.Any(node => node.Slug == slug));

    public void Add(ServiceNode node) => Items.Add(node);

    public void Remove(ServiceNode node) => Items.Remove(node);
}

internal sealed class InMemoryServerMetricRepository : IServerMetricRepository
{
    public List<ServerMetric> Items { get; } = [];

    public List<(DateTimeOffset From, DateTimeOffset To)> RangeQueries { get; } = [];

    public void Add(ServerMetric metric) => Items.Add(metric);

    public void AddRange(IEnumerable<ServerMetric> metrics) => Items.AddRange(metrics);

    public Task<ServerMetric?> GetLatestAsync(Guid serviceNodeId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Items
            .Where(metric => metric.ServiceNodeId == serviceNodeId)
            .MaxBy(metric => metric.RecordedAtUtc));

    public Task<IReadOnlyList<ServerMetric>> GetRangeAsync(
        Guid serviceNodeId,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken cancellationToken = default)
    {
        RangeQueries.Add((fromUtc, toUtc));
        return Task.FromResult<IReadOnlyList<ServerMetric>>(Items
            .Where(metric => metric.ServiceNodeId == serviceNodeId
                && metric.RecordedAtUtc >= fromUtc
                && metric.RecordedAtUtc < toUtc)
            .OrderBy(metric => metric.RecordedAtUtc)
            .ToList());
    }

    public Task<int> DeleteRecordedBeforeAsync(DateTimeOffset cutoffUtc, int batchSize, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}

internal sealed class InMemoryAuditLogRepository : IAuditLogRepository
{
    public List<AuditLogEntry> Items { get; } = [];

    public void Add(AuditLogEntry entry) => Items.Add(entry);

    public Task<IReadOnlyList<AuditLogEntry>> ListRecentAsync(int take, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<AuditLogEntry>>(Items.OrderByDescending(entry => entry.OccurredAtUtc).Take(take).ToList());
}

internal sealed class InMemoryMaintenanceModeRepository : IMaintenanceModeRepository
{
    public MaintenanceMode? Item { get; private set; }

    public Task<MaintenanceMode?> GetAsync(CancellationToken cancellationToken = default) => Task.FromResult(Item);

    public void Add(MaintenanceMode mode) => Item = mode;
}

internal sealed class FixedActor(Actor actor) : ICurrentActor
{
    public static readonly Actor Admin = new(Guid.Parse("01938a9e-0000-7000-8000-000000000001"), "octo-admin");

    public FixedActor() : this(Admin)
    {
    }

    public Task<Actor> GetAsync(CancellationToken cancellationToken = default) => Task.FromResult(actor);
}

internal sealed class FakeUnitOfWork : IUnitOfWork
{
    public int SaveCount { get; private set; }

    /// <summary>When set, the next save throws this instead of succeeding.</summary>
    public Exception? FailNextSaveWith { get; set; }

    public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        if (FailNextSaveWith is { } exception)
        {
            FailNextSaveWith = null;
            throw exception;
        }

        SaveCount++;
        return Task.FromResult(1);
    }
}

internal sealed class InMemoryServiceStatusChangeRepository : IServiceStatusChangeRepository
{
    public List<ServiceStatusChange> Items { get; } = [];

    public void Add(ServiceStatusChange change) => Items.Add(change);

    /// <summary>Test helper: moves the node to <paramref name="status"/> and stores the transition.</summary>
    public void Record(ServiceNode node, Hanys.Domain.Enums.ServiceStatus status, DateTimeOffset at, string reason)
    {
        if (node.RecordStatus(status, at, reason) is { } change)
        {
            Items.Add(change);
        }
    }

    public Task<(Hanys.Domain.Enums.ServiceStatus StatusAtStart, IReadOnlyList<ServiceStatusChange> Changes)> GetHistoryAsync(
        Guid serviceNodeId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default)
    {
        var mine = Items.Where(change => change.ServiceNodeId == serviceNodeId).OrderBy(change => change.ChangedAtUtc).ToList();
        var atStart = mine.LastOrDefault(change => change.ChangedAtUtc <= fromUtc)?.ToStatus ?? Hanys.Domain.Enums.ServiceStatus.Unknown;
        IReadOnlyList<ServiceStatusChange> inWindow = mine.Where(change => change.ChangedAtUtc > fromUtc && change.ChangedAtUtc < toUtc).ToList();
        return Task.FromResult((atStart, inWindow));
    }
}
