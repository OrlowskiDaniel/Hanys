using Hanys.Application.Interfaces.Persistence;
using Hanys.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Hanys.Infrastructure.Persistence.Repositories;

internal sealed class AuditLogRepository(ApplicationDbContext dbContext) : IAuditLogRepository
{
    public void Add(AuditLogEntry entry) => dbContext.AuditLogEntries.Add(entry);

    public async Task<IReadOnlyList<AuditLogEntry>> ListRecentAsync(int take, CancellationToken cancellationToken = default) =>
        await dbContext.AuditLogEntries
            .AsNoTracking()
            .OrderByDescending(entry => entry.OccurredAtUtc)
            .ThenByDescending(entry => entry.Id)
            .Take(take)
            .ToListAsync(cancellationToken);
}

internal sealed class MaintenanceModeRepository(ApplicationDbContext dbContext) : IMaintenanceModeRepository
{
    public Task<MaintenanceMode?> GetAsync(CancellationToken cancellationToken = default) =>
        dbContext.MaintenanceModes.SingleOrDefaultAsync(mode => mode.Id == MaintenanceMode.SingletonId, cancellationToken);

    public void Add(MaintenanceMode mode) => dbContext.MaintenanceModes.Add(mode);
}
