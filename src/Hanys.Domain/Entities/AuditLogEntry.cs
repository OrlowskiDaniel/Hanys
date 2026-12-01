using Hanys.Domain.Common;

namespace Hanys.Domain.Entities;

/// <summary>
/// One administrative action: who did what to which thing, and when. Entries are written in the
/// same transaction as the change they describe and are never edited.
/// </summary>
public sealed class AuditLogEntry
{
    public const int ActorNameMaxLength = 100;
    public const int ActionMaxLength = 64;
    public const int TargetMaxLength = 200;
    public const int DetailsMaxLength = 2000;

    private AuditLogEntry()
    {
        // Required by EF Core.
    }

    public Guid Id { get; private set; }

    public DateTimeOffset OccurredAtUtc { get; private set; }

    /// <summary>The account that acted; null for the system or an unknown visitor.</summary>
    public Guid? ActorId { get; private set; }

    /// <summary>The name shown for the actor at the time, e.g. a GitHub login or <c>system</c>.</summary>
    public string ActorName { get; private set; } = null!;

    /// <summary>A stable code such as <c>project.created</c>.</summary>
    public string Action { get; private set; } = null!;

    /// <summary>What was acted on, e.g. a project slug.</summary>
    public string? Target { get; private set; }

    /// <summary>A short human-readable note. Never secrets.</summary>
    public string? Details { get; private set; }

    public static AuditLogEntry Create(
        DateTimeOffset occurredAtUtc,
        Guid? actorId,
        string actorName,
        string action,
        string? target,
        string? details)
    {
        var now = Guard.Utc(occurredAtUtc, nameof(occurredAtUtc));
        return new AuditLogEntry
        {
            Id = Guid.CreateVersion7(now),
            OccurredAtUtc = now,
            ActorId = actorId,
            ActorName = Guard.RequiredText(Cut(actorName, ActorNameMaxLength), ActorNameMaxLength, "Actor name"),
            Action = Guard.RequiredText(action, ActionMaxLength, "Action"),
            Target = Guard.OptionalText(Cut(target, TargetMaxLength), TargetMaxLength, "Target"),
            Details = Guard.OptionalText(Cut(details, DetailsMaxLength), DetailsMaxLength, "Details"),
        };
    }

    // An audit entry must never make the change it records fail: overlong text is cut, not rejected.
    private static string? Cut(string? value, int maxLength) =>
        value is null || value.Length <= maxLength ? value : value[..(maxLength - 1)] + "…";
}
