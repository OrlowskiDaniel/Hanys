using Hanys.Application.Features.Metrics;
using Hanys.Application.Interfaces.Persistence;
using Hanys.Domain.Entities;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Hanys.UnitTests.Application;

public sealed class MetricRetentionServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Purge_uses_now_minus_retention_as_cutoff()
    {
        var repository = new FakeMetricRepository(0);
        var service = CreateService(repository, new MetricRetentionOptions { RawRetention = TimeSpan.FromDays(7) });

        await service.PurgeExpiredAsync();

        Assert.Equal(Now.AddDays(-7), Assert.Single(repository.Cutoffs));
    }

    [Fact]
    public async Task Purge_repeats_until_a_batch_is_not_full()
    {
        var repository = new FakeMetricRepository(10, 10, 3);
        var service = CreateService(repository, new MetricRetentionOptions { BatchSize = 10 });

        var deleted = await service.PurgeExpiredAsync();

        Assert.Equal(23, deleted);
        Assert.Equal(3, repository.Cutoffs.Count);
    }

    [Fact]
    public void Default_options_are_valid() => Assert.Empty(new MetricRetentionOptions().Validate());

    [Fact]
    public void Invalid_options_report_every_problem()
    {
        var options = new MetricRetentionOptions
        {
            RawRetention = TimeSpan.FromMinutes(5),
            PurgeInterval = TimeSpan.FromSeconds(5),
            BatchSize = 0
        };

        Assert.Equal(3, options.Validate().Count());
    }

    private static MetricRetentionService CreateService(IServerMetricRepository repository, MetricRetentionOptions options) =>
        new(repository, Options.Create(options), new FakeTimeProvider(Now));

    private sealed class FakeMetricRepository(params int[] deletedPerCall) : IServerMetricRepository
    {
        private int _call;

        public List<DateTimeOffset> Cutoffs { get; } = [];

        public Task<int> DeleteRecordedBeforeAsync(DateTimeOffset cutoffUtc, int batchSize, CancellationToken cancellationToken = default)
        {
            Cutoffs.Add(cutoffUtc);
            return Task.FromResult(_call < deletedPerCall.Length ? deletedPerCall[_call++] : 0);
        }

        public void Add(ServerMetric metric) => throw new NotSupportedException();

        public void AddRange(IEnumerable<ServerMetric> metrics) => throw new NotSupportedException();

        public Task<ServerMetric?> GetLatestAsync(Guid serviceNodeId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<ServerMetric>> GetRangeAsync(Guid serviceNodeId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
