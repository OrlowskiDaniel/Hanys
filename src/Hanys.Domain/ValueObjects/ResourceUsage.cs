using Hanys.Domain.Common;

namespace Hanys.Domain.ValueObjects;

/// <summary>Used and total capacity of a resource such as memory or disk, in bytes.</summary>
public sealed record ResourceUsage
{
    private ResourceUsage(long usedBytes, long totalBytes)
    {
        UsedBytes = usedBytes;
        TotalBytes = totalBytes;
    }

    public long UsedBytes { get; private init; }

    public long TotalBytes { get; private init; }

    public long FreeBytes => TotalBytes - UsedBytes;

    /// <summary>Zero when the total is unknown (0 bytes).</summary>
    public Percentage UsedPercentage =>
        TotalBytes == 0 ? Percentage.Zero : Percentage.Create(UsedBytes * 100d / TotalBytes);

    public static ResourceUsage Create(long usedBytes, long totalBytes)
    {
        if (usedBytes < 0 || totalBytes < 0)
        {
            throw new DomainValidationException("Resource usage cannot be negative.");
        }

        if (usedBytes > totalBytes)
        {
            throw new DomainValidationException(
                $"Used bytes ({usedBytes}) cannot exceed total bytes ({totalBytes}).");
        }

        return new ResourceUsage(usedBytes, totalBytes);
    }
}
