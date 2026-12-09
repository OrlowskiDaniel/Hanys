using Hanys.Domain.Entities;

namespace Hanys.Application.Interfaces.Persistence;

public interface IServerMetricRepository
{
    void Add(ServerMetric metric);

    void AddRange(IEnumerable<ServerMetric> metrics);

    Task<ServerMetric?> GetLatestAsync(Guid serviceNodeId, CancellationToken cancellationToken = default);

    /// <summary>Read-only metrics recorded in <c>[fromUtc, toUtc)</c>, oldest first.</summary>
    Task<IReadOnlyList<ServerMetric>> GetRangeAsync(
        Guid serviceNodeId,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes up to <paramref name="batchSize"/> metrics recorded before <paramref name="cutoffUtc"/>
    /// directly in the database, bypassing the unit of work.
    /// </summary>
    /// <returns>The number of rows deleted.</returns>
    Task<int> DeleteRecordedBeforeAsync(
        DateTimeOffset cutoffUtc,
        int batchSize,
        CancellationToken cancellationToken = default);
}
