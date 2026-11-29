using System.Diagnostics.CodeAnalysis;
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
    /// <exception cref="DomainValidationException">The value is not a valid slug.</exception>
    public static Slug Create(string? value)
    {
        var normalized = Normalize(value);
        var error = Validate(normalized);
        return error is null ? new Slug(normalized!) : throw new DomainValidationException(error);
    }

    /// <summary>Like <see cref="Create"/>, but returns <see langword="false"/> instead of throwing.</summary>
    public static bool TryCreate(string? value, [NotNullWhen(true)] out Slug? slug)
    {
        var normalized = Normalize(value);
        slug = Validate(normalized) is null ? new Slug(normalized!) : null;
        return slug is not null;
    }

    /// <summary>
    /// Derives a slug from a free-form name: "Docker Host_01" becomes "docker-host-01". Runs of
    /// characters that aren't letters or digits become single hyphens. Returns false when
    /// nothing usable is left (e.g. "???").
    /// </summary>
    public static bool TryCreateFromName(string? name, [NotNullWhen(true)] out Slug? slug) =>
        TryCreate(NonSlugCharacters().Replace(name?.Trim().ToLowerInvariant() ?? string.Empty, "-").Trim('-'), out slug);

    public override string ToString() => Value;

    private static string? Normalize(string? value) => value?.Trim().ToLowerInvariant();

    private static string? Validate(string? normalized)
    {
        if (string.IsNullOrEmpty(normalized))
        {
            return "Slug is required.";
        }

        if (normalized.Length > MaxLength)
        {
            return $"Slug must be at most {MaxLength} characters.";
        }

        return Pattern().IsMatch(normalized)
            ? null
            : "Slug may only contain lowercase letters, digits and single hyphens between them.";
    }

    [GeneratedRegex("^[a-z0-9]+(?:-[a-z0-9]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    [GeneratedRegex("[^a-z0-9]+", RegexOptions.CultureInvariant)]
    private static partial Regex NonSlugCharacters();
}
