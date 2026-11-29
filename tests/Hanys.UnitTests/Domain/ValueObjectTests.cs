using Hanys.Domain.Common;
using Hanys.Domain.ValueObjects;

namespace Hanys.UnitTests.Domain;

public sealed class SlugTests
{
    [Theory]
    [InlineData("home-server", "home-server")]
    [InlineData("  Home-Server ", "home-server")]
    [InlineData("node1", "node1")]
    public void Create_normalizes_valid_slugs(string input, string expected) =>
        Assert.Equal(expected, Slug.Create(input).Value);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("-leading")]
    [InlineData("trailing-")]
    [InlineData("double--hyphen")]
    [InlineData("under_score")]
    [InlineData("spa ce")]
    [InlineData("zażółć")]
    public void Create_rejects_invalid_slugs(string? input) =>
        Assert.Throws<DomainValidationException>(() => Slug.Create(input));

    [Fact]
    public void Create_rejects_slugs_over_max_length() =>
        Assert.Throws<DomainValidationException>(() => Slug.Create(new string('a', Slug.MaxLength + 1)));

    [Fact]
    public void TryCreate_returns_false_instead_of_throwing()
    {
        Assert.False(Slug.TryCreate("Not Valid!", out var invalid));
        Assert.Null(invalid);
        Assert.True(Slug.TryCreate(" Valid ", out var valid));
        Assert.Equal("valid", valid.Value);
    }

    [Theory]
    [InlineData("docker-host", "docker-host")]
    [InlineData("Docker Host_01", "docker-host-01")]
    [InlineData("  node.lan  ", "node-lan")]
    [InlineData("--a--b--", "a-b")]
    public void Names_become_slugs(string name, string expected)
    {
        Assert.True(Slug.TryCreateFromName(name, out var slug));
        Assert.Equal(expected, slug.Value);
    }

    [Theory]
    [InlineData("???")]
    [InlineData("")]
    [InlineData(null)]
    public void Names_with_nothing_usable_are_rejected(string? name) =>
        Assert.False(Slug.TryCreateFromName(name, out _));

    [Fact]
    public void Slugs_with_the_same_value_are_equal() =>
        Assert.Equal(Slug.Create("hanys"), Slug.Create("HANYS"));
}

public sealed class PercentageTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(55.5)]
    [InlineData(100)]
    public void Create_accepts_values_from_0_to_100(double value) =>
        Assert.Equal(value, Percentage.Create(value).Value);

    [Theory]
    [InlineData(-0.01)]
    [InlineData(100.01)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Create_rejects_out_of_range_values(double value) =>
        Assert.Throws<DomainValidationException>(() => Percentage.Create(value));
}

public sealed class ResourceUsageTests
{
    [Fact]
    public void Exposes_free_bytes_and_used_percentage()
    {
        var usage = ResourceUsage.Create(usedBytes: 25, totalBytes: 100);

        Assert.Equal(75, usage.FreeBytes);
        Assert.Equal(Percentage.Create(25), usage.UsedPercentage);
    }

    [Fact]
    public void Unknown_total_reports_zero_percent() =>
        Assert.Equal(Percentage.Zero, ResourceUsage.Create(0, 0).UsedPercentage);

    [Theory]
    [InlineData(-1, 10)]
    [InlineData(0, -1)]
    [InlineData(11, 10)]
    public void Create_rejects_impossible_usage(long used, long total) =>
        Assert.Throws<DomainValidationException>(() => ResourceUsage.Create(used, total));

    [Fact]
    public void Usages_with_the_same_values_are_equal() =>
        Assert.Equal(ResourceUsage.Create(1, 2), ResourceUsage.Create(1, 2));
}
