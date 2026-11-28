using Hanys.Domain.ValueObjects;

namespace Hanys.Application.Interfaces.Monitoring;

/// <summary>A normalized snapshot of one host. A null value hasn't been reported yet.</summary>
/// <param name="Host">Display name of the host (its Prometheus <c>host</c> label).</param>
/// <param name="CollectedAtUtc">When Prometheus evaluated these values.</param>
/// <param name="CpuUsage">Share of CPU time in use over the last minute, all cores. Null for
/// about a minute after start-up, while there's too little data for a rate.</param>
/// <param name="Disk">The primary disk: <c>/</c> on Linux.</param>
public sealed record HostMetrics(
    string Host,
    DateTimeOffset CollectedAtUtc,
    Percentage? CpuUsage,
    ResourceUsage? Memory,
    ResourceUsage? Disk,
    TimeSpan? Uptime);
