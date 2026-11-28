namespace Hanys.Contracts.Responses;

public sealed record MetricSnapshotResponse(
    DateTimeOffset RecordedAtUtc,
    double CpuUsagePercent,
    ResourceUsageResponse Memory,
    ResourceUsageResponse Disk,
    long UptimeSeconds);

public sealed record ResourceUsageResponse(long UsedBytes, long TotalBytes, double UsedPercent);
