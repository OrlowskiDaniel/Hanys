namespace Hanys.Web.Api.Security;

/// <summary>
/// Per-client limit on <c>/api</c> (endpoints, OpenAPI document and docs page together).
/// A sliding window: <see cref="PermitLimit"/> requests per <see cref="Window"/>, with the window
/// moving in <see cref="SegmentsPerWindow"/> steps so there's no burst at each window boundary.
/// Clients are told when to retry (429 with <c>Retry-After</c>).
/// </summary>
public sealed class ApiRateLimitOptions
{
    public const string SectionName = "Api:RateLimiting";

    public bool Enabled { get; set; } = true;

    public int PermitLimit { get; set; } = 60;

    public TimeSpan Window { get; set; } = TimeSpan.FromMinutes(1);

    public int SegmentsPerWindow { get; set; } = 6;

    public IEnumerable<string> Validate()
    {
        if (PermitLimit < 1)
        {
            yield return $"{SectionName}:{nameof(PermitLimit)} must be at least 1.";
        }

        if (Window < TimeSpan.FromSeconds(1))
        {
            yield return $"{SectionName}:{nameof(Window)} must be at least 1 second.";
        }

        if (SegmentsPerWindow < 1)
        {
            yield return $"{SectionName}:{nameof(SegmentsPerWindow)} must be at least 1.";
        }
    }
}
