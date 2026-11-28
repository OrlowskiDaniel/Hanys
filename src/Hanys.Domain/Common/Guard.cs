namespace Hanys.Domain.Common;

internal static class Guard
{
    public static string RequiredText(string? value, int maxLength, string name)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            throw new DomainValidationException($"{name} is required.");
        }

        return MaxLength(trimmed, maxLength, name);
    }

    public static string? OptionalText(string? value, int maxLength, string name)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : MaxLength(trimmed, maxLength, name);
    }

    public static Uri? OptionalHttpUrl(Uri? value, int maxLength, string name)
    {
        if (value is null)
        {
            return null;
        }

        if (!value.IsAbsoluteUri || (value.Scheme != Uri.UriSchemeHttps && value.Scheme != Uri.UriSchemeHttp))
        {
            throw new DomainValidationException($"{name} must be an absolute http or https URL.");
        }

        MaxLength(value.AbsoluteUri, maxLength, name);
        return value;
    }

    /// <summary>PostgreSQL <c>timestamptz</c> stores UTC, so every timestamp is normalized here.</summary>
    public static DateTimeOffset Utc(DateTimeOffset value, string name)
    {
        if (value == default)
        {
            throw new DomainValidationException($"{name} is required.");
        }

        return value.ToUniversalTime();
    }

    public static Guid NotEmpty(Guid value, string name) =>
        value == Guid.Empty ? throw new DomainValidationException($"{name} is required.") : value;

    private static string MaxLength(string value, int maxLength, string name) =>
        value.Length > maxLength
            ? throw new DomainValidationException($"{name} must be at most {maxLength} characters.")
            : value;
}
