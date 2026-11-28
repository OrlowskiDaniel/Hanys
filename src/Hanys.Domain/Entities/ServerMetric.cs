namespace Hanys.Domain.Entities;

/// <summary>A point-in-time resource snapshot for a <see cref="ServiceNode"/>.</summary>
public sealed class ServerMetric
{
    public long Id { get; init; }

    public Guid ServiceNodeId { get; set; }

    public ServiceNode? ServiceNode { get; set; }

    public DateTimeOffset RecordedAtUtc { get; init; }

    public double CpuUsagePercent { get; init; }

    public long MemoryUsedBytes { get; init; }

    public long MemoryTotalBytes { get; init; }

    public long DiskUsedBytes { get; init; }

    public long DiskTotalBytes { get; init; }

    public long UptimeSeconds { get; init; }
}
