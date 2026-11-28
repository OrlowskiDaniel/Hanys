using Hanys.Domain.Common;
using Hanys.Domain.ValueObjects;

namespace Hanys.Domain.Entities;

/// <summary>An immutable, point-in-time resource snapshot for a <see cref="ServiceNode"/>.</summary>
public sealed class ServerMetric
{
    private ServerMetric()
    {
        // Required by EF Core.
    }

    public long Id { get; private set; }

    public Guid ServiceNodeId { get; private set; }

    public DateTimeOffset RecordedAtUtc { get; private set; }

    public Percentage CpuUsage { get; private set; }

    public ResourceUsage Memory { get; private set; } = null!;

    public ResourceUsage Disk { get; private set; } = null!;

    /// <summary>Uptime in whole seconds; <see cref="Record"/> truncates any fraction.</summary>
    public TimeSpan Uptime { get; private set; }

    public static ServerMetric Record(
        Guid serviceNodeId,
        DateTimeOffset recordedAtUtc,
        Percentage cpuUsage,
        ResourceUsage memory,
        ResourceUsage disk,
        TimeSpan uptime)
    {
        ArgumentNullException.ThrowIfNull(memory);
        ArgumentNullException.ThrowIfNull(disk);

        if (uptime < TimeSpan.Zero)
        {
            throw new DomainValidationException("Uptime cannot be negative.");
        }

        return new ServerMetric
        {
            ServiceNodeId = Guard.NotEmpty(serviceNodeId, "Service node id"),
            RecordedAtUtc = Guard.Utc(recordedAtUtc, nameof(recordedAtUtc)),
            CpuUsage = cpuUsage,
            Memory = memory,
            Disk = disk,
            // Second precision is all uptime needs, and it is what gets stored.
            // Normalizing here keeps the snapshot identical before and after persistence.
            Uptime = TimeSpan.FromTicks(uptime.Ticks - (uptime.Ticks % TimeSpan.TicksPerSecond))
        };
    }
}
