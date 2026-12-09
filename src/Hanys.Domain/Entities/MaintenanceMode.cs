using Hanys.Domain.Common;

namespace Hanys.Domain.Entities;

/// <summary>
/// Whether the public site is closed for maintenance. There is exactly one row
/// (<see cref="SingletonId"/>); it's stored so the setting survives a restart.
/// </summary>
public sealed class MaintenanceMode
{
    public const int SingletonId = 1;
    public const int MessageMaxLength = 500;
    public const int ChangedByMaxLength = 100;

    private MaintenanceMode()
    {
        // Required by EF Core.
    }

    public int Id { get; private set; }

    public bool IsEnabled { get; private set; }

    /// <summary>Shown to visitors while enabled. Plain text.</summary>
    public string? Message { get; private set; }

    public DateTimeOffset ChangedAtUtc { get; private set; }

    public string ChangedBy { get; private set; } = null!;

    public static MaintenanceMode CreateDisabled(DateTimeOffset nowUtc) => new()
    {
        Id = SingletonId,
        IsEnabled = false,
        ChangedAtUtc = Guard.Utc(nowUtc, nameof(nowUtc)),
        ChangedBy = "system"
    };

    public void Set(bool enabled, string? message, string changedBy, DateTimeOffset nowUtc)
    {
        IsEnabled = enabled;
        Message = Guard.OptionalText(message, MessageMaxLength, "Maintenance message");
        ChangedBy = Guard.RequiredText(changedBy, ChangedByMaxLength, "Changed by");
        ChangedAtUtc = Guard.Utc(nowUtc, nameof(nowUtc));
    }
}
