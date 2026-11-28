using Hanys.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Hanys.Infrastructure.Persistence.Configurations;

internal static class ValueConverters
{
    public static readonly ValueConverter<Slug, string> Slug =
        new(slug => slug.Value, value => Domain.ValueObjects.Slug.Create(value));

    public static readonly ValueConverter<Percentage, double> Percentage =
        new(percentage => percentage.Value, value => Domain.ValueObjects.Percentage.Create(value));

    public static readonly ValueConverter<TimeSpan, long> WholeSeconds =
        new(span => (long)span.TotalSeconds, seconds => TimeSpan.FromSeconds(seconds));
}
