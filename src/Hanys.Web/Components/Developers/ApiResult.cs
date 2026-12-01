namespace Hanys.Web.Components.Developers;

/// <summary>What the browser got back for a live example request (from <c>api-explorer.js</c>).</summary>
/// <param name="Status">HTTP status; 0 when the request never got an answer.</param>
/// <param name="Body">Pretty-printed when it's JSON; cut off after a few thousand characters.</param>
public sealed record ApiResult(
    int Status,
    string StatusText,
    int DurationMs,
    string? ContentType,
    string? RetryAfter,
    string Body,
    bool Truncated)
{
    public string StatusClass => Status switch
    {
        >= 200 and < 300 => "is-ok",
        429 or (>= 400 and < 500) => "is-warn",
        _ => "is-bad"
    };
}
