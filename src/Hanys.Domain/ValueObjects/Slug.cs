using System.Text.RegularExpressions;
using Hanys.Domain.Common;

namespace Hanys.Domain.ValueObjects;

/// <summary>A lowercase, URL-safe identifier such as <c>home-server</c>.</summary>
public sealed partial record Slug
{
    public const int MaxLength = 120;

    private Slug(string value) => Value = value;

    public string Value { get; }

    /// <summary>Trims and lowercases <paramref name="value"/>, then validates it.</summary>
    public static Slug Create(string? value)
    {
        var normalized = value?.Trim().ToLowerInvariant();

        if (string.IsNullOrEmpty(normalized))
        {
            throw new DomainValidationException("Slug is required.");
        }

        if (normalized.Length > MaxLength)
        {
            throw new DomainValidationException($"Slug must be at most {MaxLength} characters.");
        }

        if (!Pattern().IsMatch(normalized))
        {
            throw new DomainValidationException(
                "Slug may only contain lowercase letters, digits and single hyphens between them.");
        }

        return new Slug(normalized);
    }

    public override string ToString() => Value;

    [GeneratedRegex("^[a-z0-9]+(?:-[a-z0-9]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}
