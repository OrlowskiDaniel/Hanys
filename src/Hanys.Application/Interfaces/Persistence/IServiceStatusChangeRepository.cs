using Hanys.Domain.Entities;
using Hanys.Domain.Enums;

namespace Hanys.Application.Interfaces.Persistence;

public interface IServiceStatusChangeRepository
{
    void Add(ServiceStatusChange change);

    /// <summary>
    /// Transitions in <c>[fromUtc, toUtc)</c>, oldest first, plus the status in force at
    /// <paramref name="fromUtc"/> (the target of the last earlier transition, or Unknown).
    /// </summary>
    Task<(ServiceStatus StatusAtStart, IReadOnlyList<ServiceStatusChange> Changes)> GetHistoryAsync(
        Guid serviceNodeId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default);
}
