using System.Text.RegularExpressions;

namespace Hanys.Web.Api;

/// <summary>
/// URL-segment versioning: <c>/api/v1/...</c>. A version is a frozen contract: breaking changes
/// (removing or renaming a field, changing its meaning) go in a new version mapped next to the
/// old one, which then keeps working until it's retired. Adding fields is not breaking.
/// Each version has its own OpenAPI document, named after it.
/// </summary>
public static partial class ApiVersions
{
    public const string RoutePrefix = "/api";

    public const string V1 = "v1";

    /// <summary>Sent on every API response in the <see cref="SupportedVersionsHeader"/> header.</summary>
    public static readonly IReadOnlyList<string> Supported = [V1];

    public const string SupportedVersionsHeader = "api-supported-versions";

    public static bool IsApiRequest(HttpContext context) => context.Request.Path.StartsWithSegments(RoutePrefix);

    /// <summary>
    /// The version named in an API path (<c>/api/v7/...</c> → <c>v7</c>), whether or not it exists;
    /// null when the path doesn't name one.
    /// </summary>
    public static string? RequestedVersion(PathString path)
    {
        if (!path.StartsWithSegments(RoutePrefix, out var remaining) || !remaining.HasValue)
        {
            return null;
        }

        var segment = remaining.Value!.TrimStart('/').Split('/', 2)[0];
        return VersionSegment().IsMatch(segment) ? segment.ToLowerInvariant() : null;
    }

    public static bool IsSupported(string version) => Supported.Contains(version, StringComparer.OrdinalIgnoreCase);

    [GeneratedRegex(@"^[vV]\d+(\.\d+)?$")]
    private static partial Regex VersionSegment();
}
