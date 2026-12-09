using Hanys.Application.Interfaces.Monitoring;
using Hanys.Application.Interfaces.Persistence;
using Hanys.Domain.Enums;
using Hanys.Domain.ValueObjects;
using Microsoft.Extensions.Logging;

namespace Hanys.Application.Features.ServiceHealth;

/// <summary>
/// One check of one service: probe it, update its in-memory status, and store the transition
/// when the status changed. Scoped (one per check) for the database work.
/// </summary>
public sealed partial class ServiceHealthChecker(
    IServiceProbe probe,
    ServiceHealthTracker tracker,
    IServiceNodeRepository nodes,
    IServiceStatusChangeRepository history,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider,
    ILogger<ServiceHealthChecker> logger)
{
    public async Task<ServiceHealthSnapshot> CheckAsync(MonitoredServiceDefinition service, CancellationToken cancellationToken)
    {
        var result = await probe.ProbeAsync(service, cancellationToken);
        var now = timeProvider.GetUtcNow();
        var previous = tracker.Get(service.Slug)?.Status ?? ServiceStatus.Unknown;
        var (snapshot, pendingReason) = tracker.Record(service, result, now);

        if (snapshot.Status != previous && snapshot.Status == ServiceStatus.Unavailable)
        {
            LogBecameUnavailable(service.Slug, snapshot.ConsecutiveFailures, snapshot.LastCode);
        }
        else if (snapshot.Status != previous)
        {
            LogStatusChanged(service.Slug, previous, snapshot.Status, snapshot.LastCode);
        }

        if (pendingReason is not null)
        {
            await StoreAsync(service.Slug, snapshot.Status, now, pendingReason, cancellationToken);
        }

        return snapshot;
    }

    /// <summary>
    /// A failure here (database down) is logged and the status stays pending, so the next check
    /// retries. Live status keeps working either way.
    /// </summary>
    private async Task StoreAsync(string slug, ServiceStatus status, DateTimeOffset at, string reason, CancellationToken cancellationToken)
    {
        try
        {
            var node = await nodes.GetBySlugAsync(Slug.Create(slug), cancellationToken);
            if (node is null)
            {
                return; // Not synced yet; the next check retries once it is.
            }

            if (node.RecordStatus(status, at, reason) is { } change)
            {
                history.Add(change);
            }

            await unitOfWork.SaveChangesAsync(cancellationToken);
            tracker.MarkStored(slug, status);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogStoreFailed(exception, slug);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Service '{Slug}' is unavailable after {Failures} failed checks ({Code})")]
    private partial void LogBecameUnavailable(string slug, int failures, string? code);

    [LoggerMessage(Level = LogLevel.Information, Message = "Service '{Slug}' is now {Status} (was {Previous}, check: {Code})")]
    private partial void LogStatusChanged(string slug, ServiceStatus previous, ServiceStatus status, string? code);

    [LoggerMessage(Level = LogLevel.Error, Message = "Storing the status of service '{Slug}' failed; retrying on its next check")]
    private partial void LogStoreFailed(Exception exception, string slug);
}
