using Hanys.Domain.Common;

namespace Hanys.Domain.ValueObjects;

/// <summary>A value between 0 and 100 inclusive.</summary>
public readonly record struct Percentage
{
    public static readonly Percentage Zero = new(0);

    private Percentage(double value) => Value = value;

    public double Value { get; }

    public static Percentage Create(double value)
    {
        if (double.IsNaN(value) || value < 0 || value > 100)
        {
            throw new DomainValidationException($"Percentage must be between 0 and 100, but was {value}.");
        }

        return new Percentage(value);
    }

    public override string ToString() => $"{Value:0.##}%";
}
