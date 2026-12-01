using Hanys.Domain.Entities;

namespace Hanys.Application.Interfaces.Persistence;

public interface IAuditLogRepository
{
    void Add(AuditLogEntry entry);

    /// <summary>Newest first, read-only.</summary>
    Task<IReadOnlyList<AuditLogEntry>> ListRecentAsync(int take, CancellationToken cancellationToken = default);
}

public interface IMaintenanceModeRepository
{
    /// <summary>The single row, tracked for updates; null until it's first saved.</summary>
    Task<MaintenanceMode?> GetAsync(CancellationToken cancellationToken = default);

    void Add(MaintenanceMode mode);
}
