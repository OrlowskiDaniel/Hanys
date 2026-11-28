using Hanys.Application.Interfaces.Persistence;
using Hanys.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Hanys.Infrastructure.Persistence.Repositories;

internal sealed class ServerMetricRepository(ApplicationDbContext dbContext) : IServerMetricRepository
{
    public void Add(ServerMetric metric) => dbContext.ServerMetrics.Add(metric);

    public void AddRange(IEnumerable<ServerMetric> metrics) => dbContext.ServerMetrics.AddRange(metrics);

    public Task<ServerMetric?> GetLatestAsync(Guid serviceNodeId, CancellationToken cancellationToken = default) =>
        dbContext.ServerMetrics
            .AsNoTracking()
            .Where(metric => metric.ServiceNodeId == serviceNodeId)
            .OrderByDescending(metric => metric.RecordedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<ServerMetric>> GetRangeAsync(
        Guid serviceNodeId,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken cancellationToken = default)
    {
        if (fromUtc > toUtc)
        {
            throw new ArgumentException("The range start must not be after its end.", nameof(fromUtc));
        }

        var from = fromUtc.ToUniversalTime();
        var to = toUtc.ToUniversalTime();

        return await dbContext.ServerMetrics
            .AsNoTracking()
            .Where(metric => metric.ServiceNodeId == serviceNodeId
                && metric.RecordedAtUtc >= from
                && metric.RecordedAtUtc < to)
            .OrderBy(metric => metric.RecordedAtUtc)
            .ToListAsync(cancellationToken);
    }

    public Task<int> DeleteRecordedBeforeAsync(
        DateTimeOffset cutoffUtc,
        int batchSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);

        var cutoff = cutoffUtc.ToUniversalTime();

        return dbContext.ServerMetrics
            .Where(metric => metric.RecordedAtUtc < cutoff)
            .OrderBy(metric => metric.Id)
            .Take(batchSize)
            .ExecuteDeleteAsync(cancellationToken);
    }
}
