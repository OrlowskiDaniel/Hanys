using Hanys.Application.Interfaces.Persistence;
using Microsoft.Extensions.Options;

namespace Hanys.Application.Features.Metrics;

/// <summary>
/// Retention strategy for raw metrics: snapshots older than
/// <see cref="MetricRetentionOptions.RawRetention"/> are deleted in batches.
/// </summary>
public sealed class MetricRetentionService(
    IServerMetricRepository metrics,
    IOptions<MetricRetentionOptions> options,
    TimeProvider timeProvider)
{
    /// <returns>The total number of metrics deleted.</returns>
    public async Task<int> PurgeExpiredAsync(CancellationToken cancellationToken = default)
    {
        var settings = options.Value;
        var cutoff = timeProvider.GetUtcNow() - settings.RawRetention;

        var total = 0;
        int deleted;
        do
        {
            deleted = await metrics.DeleteRecordedBeforeAsync(cutoff, settings.BatchSize, cancellationToken);
            total += deleted;
        }
        while (deleted == settings.BatchSize);

        return total;
    }
}
