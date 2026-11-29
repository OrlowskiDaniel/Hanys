using Hanys.Application.Interfaces.Persistence;
using Hanys.Domain.Entities;
using Hanys.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace Hanys.Infrastructure.Persistence.Repositories;

internal sealed class ServiceStatusChangeRepository(ApplicationDbContext dbContext) : IServiceStatusChangeRepository
{
    public void Add(ServiceStatusChange change) => dbContext.ServiceStatusChanges.Add(change);

    public async Task<(ServiceStatus StatusAtStart, IReadOnlyList<ServiceStatusChange> Changes)> GetHistoryAsync(
        Guid serviceNodeId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default)
    {
        var from = fromUtc.ToUniversalTime();
        var to = toUtc.ToUniversalTime();
        var changes = dbContext.ServiceStatusChanges.AsNoTracking().Where(change => change.ServiceNodeId == serviceNodeId);

        var atStart = await changes
            .Where(change => change.ChangedAtUtc <= from)
            .OrderByDescending(change => change.ChangedAtUtc)
            .Select(change => (ServiceStatus?)change.ToStatus)
            .FirstOrDefaultAsync(cancellationToken);

        var inWindow = await changes
            .Where(change => change.ChangedAtUtc > from && change.ChangedAtUtc < to)
            .OrderBy(change => change.ChangedAtUtc)
            .ToListAsync(cancellationToken);

        return (atStart ?? ServiceStatus.Unknown, inWindow);
    }
}
