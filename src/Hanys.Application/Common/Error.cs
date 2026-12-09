namespace Hanys.Application.Common;

public enum ErrorType
{
    Validation,
    NotFound,
    Conflict,

    /// <summary>A dependency such as Prometheus is down or not responding; worth retrying later.</summary>
    Unavailable
}

/// <summary>An expected failure. The presentation layer maps <see cref="Type"/> to a status code.</summary>
/// <param name="Code">Stable, machine-readable code such as <c>project.not_found</c>.</param>
/// <param name="Fields">Per-field messages, keyed by camelCase request property; only for validation errors.</param>
public sealed record Error(
    string Code,
    string Message,
    ErrorType Type,
    IReadOnlyDictionary<string, string[]>? Fields = null)
{
    public static Error NotFound(string code, string message) => new(code, message, ErrorType.NotFound);

    public static Error Conflict(string code, string message) => new(code, message, ErrorType.Conflict);

    public static Error Unavailable(string code, string message) => new(code, message, ErrorType.Unavailable);

    public static Error Validation(IReadOnlyDictionary<string, string[]> fields) =>
        new("validation_failed", "One or more validation errors occurred.", ErrorType.Validation, fields);
}
