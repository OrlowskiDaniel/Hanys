using Hanys.Application.Interfaces.Monitoring;
using Hanys.Domain.ValueObjects;

namespace Hanys.Infrastructure.Monitoring;

/// <summary>
/// Turns raw Prometheus numbers into domain values. Prometheus values are doubles: rates can
/// land a hair outside their range (a CPU ratio of 1.0000001) and gauges can briefly disagree
/// (used memory read a moment after total). Those are clamped instead of failing the whole
/// snapshot. Missing values stay null rather than turning into a misleading 0, and so do NaN
/// and infinities (a rate over a counter reset, a division by zero in a recording rule).
/// </summary>
internal static class MetricNormalizer
{
    /// <summary>A 0-1 ratio as a percentage, clamped to 0-100.</summary>
    public static Percentage? ToPercentage(double? ratio) =>
        Finite(ratio) is { } value ? Percentage.Create(Math.Clamp(value, 0, 1) * 100) : null;

    /// <summary>A byte count, rounded and kept non-negative.</summary>
    public static long? ToBytes(double? bytes) => Finite(bytes) switch
    {
        null => null,
        <= 0 => 0,
        >= long.MaxValue => long.MaxValue,
        { } value => (long)Math.Round(value)
    };

    /// <summary>Used and total bytes. Null unless both are known and the total is positive;
    /// used is clamped to the total.</summary>
    public static ResourceUsage? ToResourceUsage(double? usedBytes, double? totalBytes)
    {
        if (ToBytes(totalBytes) is not ({ } total and > 0) || ToBytes(usedBytes) is not { } used)
        {
            return null;
        }

        return ResourceUsage.Create(Math.Min(used, total), total);
    }

    private const double MaxDurationSeconds = 100 * 365.25 * 24 * 3600; // 100 years: far beyond any real uptime.

    /// <summary>Seconds as a whole-second, non-negative duration.</summary>
    public static TimeSpan? ToDuration(double? seconds) =>
        Finite(seconds) is { } value ? TimeSpan.FromSeconds(Math.Floor(Math.Clamp(value, 0, MaxDurationSeconds))) : null;

    /// <summary>CPU in cores, kept non-negative.</summary>
    public static double? ToCores(double? cores) => Finite(cores) is { } value ? Math.Max(value, 0) : null;

    /// <summary>cAdvisor's health value: 1 healthy, 0 unhealthy or starting, -1 no health check.</summary>
    public static ContainerHealth ToHealth(double? value) => value switch
    {
        1 => ContainerHealth.Healthy,
        0 => ContainerHealth.Unhealthy,
        -1 => ContainerHealth.NoHealthCheck,
        _ => ContainerHealth.Unknown
    };

    // The client already drops non-finite samples; this keeps the normalizer safe on its own,
    // since (long)NaN and Percentage.Create(NaN) would give garbage or throw.
    private static double? Finite(double? value) => value is { } number && double.IsFinite(number) ? number : null;
}
