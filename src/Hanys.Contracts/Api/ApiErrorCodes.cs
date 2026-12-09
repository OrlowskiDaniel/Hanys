namespace Hanys.Contracts.Api;

/// <summary>
/// Codes in the <c>code</c> member of API problem details that aren't tied to one resource.
/// Resource errors use their own codes, such as <c>project.not_found</c> or <c>monitoring.unavailable</c>.
/// Every problem also has a <c>traceId</c> to quote when reporting an issue.
/// </summary>
public static class ApiErrorCodes
{
    /// <summary>One or more query or route values are invalid; <c>errors</c> lists them by field.</summary>
    public const string ValidationFailed = "validation_failed";

    public const string BadRequest = "bad_request";

    /// <summary>No endpoint exists at this path.</summary>
    public const string RouteNotFound = "route_not_found";

    /// <summary>The path names an API version that doesn't exist; <c>supportedVersions</c> lists the ones that do.</summary>
    public const string UnsupportedApiVersion = "api_version_unsupported";

    /// <summary>The API is read-only; only GET is accepted.</summary>
    public const string MethodNotAllowed = "method_not_allowed";

    /// <summary>Too many requests from this client; retry after the <c>Retry-After</c> header's seconds.</summary>
    public const string RateLimited = "rate_limited";

    public const string InternalError = "internal_error";

    /// <summary>The site is down for maintenance (503); retry after the <c>Retry-After</c> header's seconds.</summary>
    public const string Maintenance = "maintenance";

    /// <summary>Fallback for any other status code.</summary>
    public const string HttpError = "http_error";
}
