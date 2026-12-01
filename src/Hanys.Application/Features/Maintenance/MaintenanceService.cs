using Hanys.Application.Common;
using Hanys.Application.Features.Audit;
using Hanys.Application.Interfaces.Identity;
using Hanys.Application.Interfaces.Persistence;
using Hanys.Domain.Entities;

namespace Hanys.Application.Features.Maintenance;

/// <summary>The maintenance setting as the app currently applies it.</summary>
public sealed record MaintenanceStatus(bool IsEnabled, string? Message, DateTimeOffset? ChangedAtUtc, string? ChangedBy)
{
    public static readonly MaintenanceStatus Off = new(false, null, null, null);
}

/// <summary>
/// In-memory copy of the maintenance setting (singleton), so checking it costs nothing per
/// request and never waits on the database. Loaded at startup in the background and updated
/// whenever an admin changes it. Until it's loaded (or if the database can't be read), the site
/// is open.
/// </summary>
public sealed class MaintenanceState
{
    private readonly Lock _gate = new();
    private MaintenanceStatus _current = MaintenanceStatus.Off;
    private bool _loaded;

    public MaintenanceStatus Current
    {
        get { lock (_gate) { return _current; } }
    }

    public bool IsLoaded
    {
        get { lock (_gate) { return _loaded; } }
    }

    public void Apply(MaintenanceStatus status)
    {
        lock (_gate)
        {
            _current = status;
            _loaded = true;
        }
    }
}

public sealed class MaintenanceService(
    IMaintenanceModeRepository modes,
    IUnitOfWork unitOfWork,
    AuditTrail audit,
    ICurrentActor currentActor,
    MaintenanceState state,
    TimeProvider timeProvider)
{
    /// <summary>Reads the stored setting and refreshes the in-memory copy.</summary>
    public async Task<MaintenanceStatus> LoadAsync(CancellationToken cancellationToken = default)
    {
        var status = ToStatus(await modes.GetAsync(cancellationToken));
        state.Apply(status);
        return status;
    }

    public async Task<Result<MaintenanceStatus>> SetAsync(bool enabled, string? message, CancellationToken cancellationToken = default)
    {
        var errors = new ValidationErrors();
        if (message?.Trim().Length > MaintenanceMode.MessageMaxLength)
        {
            errors.Add("message", $"Message must be at most {MaintenanceMode.MessageMaxLength} characters.");
        }

        if (errors.HasErrors)
        {
            return errors.ToError();
        }

        var now = timeProvider.GetUtcNow();
        var actor = await currentActor.GetAsync(cancellationToken);
        var mode = await modes.GetAsync(cancellationToken);
        if (mode is null)
        {
            mode = MaintenanceMode.CreateDisabled(now);
            modes.Add(mode);
        }

        mode.Set(enabled, message, actor.Name, now);
        audit.Record(actor, enabled ? AuditActions.MaintenanceEnabled : AuditActions.MaintenanceDisabled,
            target: "site", details: enabled ? mode.Message : null);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        // Only after the save: a failed save leaves the site as it was.
        var status = ToStatus(mode);
        state.Apply(status);
        return status;
    }

    private static MaintenanceStatus ToStatus(MaintenanceMode? mode) => mode is null
        ? MaintenanceStatus.Off
        : new MaintenanceStatus(mode.IsEnabled, mode.Message, mode.ChangedAtUtc, mode.ChangedBy);
}
