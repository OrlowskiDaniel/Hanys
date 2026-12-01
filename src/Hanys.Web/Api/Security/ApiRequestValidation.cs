using System.Text.RegularExpressions;
using Hanys.Domain.ValueObjects;

namespace Hanys.Web.Api.Security;

/// <summary>The query parameters an endpoint accepts. Endpoints without it accept none.</summary>
internal sealed record AllowedQueryParameters(IReadOnlySet<string> Names);

/// <summary>
/// Checks every API request's parameters before the endpoint runs, so bad input is a clear 400
/// listing each problem by field, never an exception or a silently ignored value:
/// <list type="bullet">
/// <item>only the query parameters the endpoint declares (a typo like <c>?form=</c> isn't ignored),</item>
/// <item>each given once, and short,</item>
/// <item>a <c>slug</c> route value must be a valid slug.</item>
/// </list>
/// Values are only echoed back when they're harmless (short and plain), so an error response
/// can't be used to reflect arbitrary text.
/// </summary>
internal sealed partial class ApiRequestValidation : IEndpointFilter
{
    public const int MaxQueryValueLength = 64;

    public ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var allowed = http.GetEndpoint()?.Metadata.GetMetadata<AllowedQueryParameters>()?.Names;
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);

        foreach (var (name, values) in http.Request.Query)
        {
            if (allowed is null || !allowed.Contains(name))
            {
                var accepted = allowed is { Count: > 0 } ? $" Accepted: {string.Join(", ", allowed.Order(StringComparer.Ordinal))}." : " This endpoint takes none.";
                Add(errors, IsPlain(name) ? name : "query", $"Unknown query parameter.{accepted}");
            }
            else if (values.Count > 1)
            {
                Add(errors, name, "Give this parameter only once.");
            }
            else if (values[0] is { Length: > MaxQueryValueLength })
            {
                Add(errors, name, $"Must be at most {MaxQueryValueLength} characters.");
            }
        }

        if (http.Request.RouteValues.TryGetValue("slug", out var slug) && !Slug.TryCreate(slug as string, out _))
        {
            Add(errors, "slug", "Must be lowercase letters, digits and single hyphens, at most 120 characters.");
        }

        return errors.Count > 0 ? ValueTask.FromResult<object?>(ApiResults.Invalid(errors)) : next(context);
    }

    private static void Add(Dictionary<string, string[]> errors, string field, string message) =>
        errors[field] = errors.TryGetValue(field, out var existing) ? [.. existing, message] : [message];

    private static bool IsPlain(string name) => PlainName().IsMatch(name);

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]{0,31}$")]
    private static partial Regex PlainName();
}

internal static class ApiRequestValidationExtensions
{
    /// <summary>Declares the query parameters this endpoint accepts; any other is rejected.</summary>
    public static TBuilder AcceptsQuery<TBuilder>(this TBuilder builder, params string[] names)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new AllowedQueryParameters(names.ToHashSet(StringComparer.Ordinal)));
}
