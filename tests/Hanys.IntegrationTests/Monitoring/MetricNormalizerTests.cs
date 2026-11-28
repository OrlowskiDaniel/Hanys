using Hanys.Application.Interfaces.Monitoring;
using Hanys.Domain.ValueObjects;
using Hanys.Infrastructure.Monitoring;

namespace Hanys.IntegrationTests.Monitoring;

public sealed class MetricNormalizerTests
{
    [Theory]
    [InlineData(0.25, 25)]
    [InlineData(1.0000000002, 100)]
    [InlineData(-0.0000001, 0)]
    public void Ratios_become_clamped_percentages(double ratio, double expected) =>
        Assert.Equal(Percentage.Create(expected), MetricNormalizer.ToPercentage(ratio));

    [Theory]
    [InlineData(1024.4, 1024L)]
    [InlineData(1024.6, 1025L)]
    [InlineData(-5, 0L)]
    [InlineData(1e30, long.MaxValue)]
    public void Byte_counts_are_rounded_and_bounded(double bytes, long expected) =>
        Assert.Equal(expected, MetricNormalizer.ToBytes(bytes));

    [Fact]
    public void Used_is_clamped_to_total() =>
        Assert.Equal(ResourceUsage.Create(1000, 1000), MetricNormalizer.ToResourceUsage(1001, 1000));

    [Theory]
    [InlineData(null, 1000.0)]
    [InlineData(10.0, null)]
    [InlineData(0.0, 0.0)]
    public void Resource_usage_needs_both_values_and_a_positive_total(double? used, double? total) =>
        Assert.Null(MetricNormalizer.ToResourceUsage(used, total));

    [Theory]
    [InlineData(90.9, 90)]
    [InlineData(-3, 0)]
    public void Durations_are_whole_non_negative_seconds(double seconds, int expected) =>
        Assert.Equal(TimeSpan.FromSeconds(expected), MetricNormalizer.ToDuration(seconds));

    [Fact]
    public void Absurd_durations_do_not_overflow() =>
        Assert.True(MetricNormalizer.ToDuration(double.MaxValue) > TimeSpan.FromDays(365 * 99));

    [Theory]
    [InlineData(1.0, ContainerHealth.Healthy)]
    [InlineData(0.0, ContainerHealth.Unhealthy)]
    [InlineData(-1.0, ContainerHealth.NoHealthCheck)]
    [InlineData(7.0, ContainerHealth.Unknown)]
    [InlineData(null, ContainerHealth.Unknown)]
    public void Health_values_map_to_states(double? value, ContainerHealth expected) =>
        Assert.Equal(expected, MetricNormalizer.ToHealth(value));

    [Fact]
    public void Missing_values_stay_missing()
    {
        Assert.Null(MetricNormalizer.ToPercentage(null));
        Assert.Null(MetricNormalizer.ToBytes(null));
        Assert.Null(MetricNormalizer.ToDuration(null));
        Assert.Null(MetricNormalizer.ToCores(null));
    }
}
