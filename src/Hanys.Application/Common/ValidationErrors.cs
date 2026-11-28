using Hanys.Domain.Common;

namespace Hanys.Application.Common;

/// <summary>Collects every problem with a request so callers can fix them in one go.</summary>
internal sealed class ValidationErrors
{
    private readonly Dictionary<string, List<string>> _errors = new(StringComparer.Ordinal);

    public bool HasErrors => _errors.Count > 0;

    public void Add(string field, string message)
    {
        if (!_errors.TryGetValue(field, out var messages))
        {
            _errors[field] = messages = [];
        }

        messages.Add(message);
    }

    /// <summary>
    /// Runs a domain factory such as <c>Slug.Create</c> and records its rule violation against
    /// <paramref name="field"/>, so the domain stays the single source of each rule.
    /// </summary>
    public T? Capture<T>(string field, Func<T> factory) where T : class
    {
        try
        {
            return factory();
        }
        catch (DomainValidationException exception)
        {
            Add(field, exception.Message);
            return null;
        }
    }

    public void RequiredText(string field, string? value, int maxLength, string label)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            Add(field, $"{label} is required.");
        }
        else if (trimmed.Length > maxLength)
        {
            Add(field, $"{label} must be at most {maxLength} characters.");
        }
    }

    public Error ToError() =>
        Error.Validation(_errors.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray(), StringComparer.Ordinal));
}
