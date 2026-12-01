using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using Hanys.Application.Interfaces.GitHub;
using Microsoft.Extensions.Options;

namespace Hanys.Infrastructure.GitHub;

/// <summary>
/// Remembers GitHub's rate limits between calls (singleton), so Hanys stops sending requests it
/// knows will be refused instead of spending them and risking a longer ban.
/// </summary>
/// <remarks>
/// GitHub keeps a separate bucket per resource (<c>core</c> for REST, <c>graphql</c>...) and
/// reports it on every response in the <c>x-ratelimit-*</c> headers. Secondary limits (too many
/// requests too fast) come as a 403 or 429 with <c>retry-after</c>.
/// See https://docs.github.com/rest/using-the-rest-api/rate-limits-for-the-rest-api.
/// </remarks>
internal sealed class GitHubRateLimiter(TimeProvider timeProvider, IOptions<GitHubOptions> options)
{
    /// <summary>GitHub's advice when a secondary limit comes without a retry-after header.</summary>
    internal static readonly TimeSpan DefaultSecondaryBackoff = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<string, GitHubRateLimit> _limits = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _blockedUntil = new(StringComparer.Ordinal);

    public GitHubRateLimit? Get(string resource) => _limits.GetValueOrDefault(resource);

    /// <returns>When to try again if a request to <paramref name="resource"/> would be refused now;
    /// null when it may be sent.</returns>
    public DateTimeOffset? RetryAt(string resource)
    {
        var now = timeProvider.GetUtcNow();

        if (_blockedUntil.TryGetValue(resource, out var blockedUntil) && blockedUntil > now)
        {
            return blockedUntil;
        }

        if (_limits.TryGetValue(resource, out var limit)
            && limit.ResetsAtUtc > now
            && limit.Remaining <= options.Value.RateLimitReserve)
        {
            return limit.ResetsAtUtc;
        }

        return null;
    }

    /// <summary>Reads the rate-limit headers of any response, successful or not.</summary>
    public void Record(HttpResponseMessage response, string defaultResource)
    {
        var resource = Header(response, "x-ratelimit-resource") ?? defaultResource;

        if (int.TryParse(Header(response, "x-ratelimit-limit"), NumberStyles.None, CultureInfo.InvariantCulture, out var max)
            && int.TryParse(Header(response, "x-ratelimit-remaining"), NumberStyles.None, CultureInfo.InvariantCulture, out var remaining)
            && long.TryParse(Header(response, "x-ratelimit-reset"), NumberStyles.None, CultureInfo.InvariantCulture, out var reset))
        {
            _limits[resource] = new GitHubRateLimit(resource, max, remaining, DateTimeOffset.FromUnixTimeSeconds(reset));
        }
    }

    /// <summary>
    /// Decides whether a refused response is a rate limit and, if so, blocks the resource until
    /// GitHub says it may be retried.
    /// </summary>
    /// <param name="errorMessage">GitHub's error text; a secondary limit can come as a bare 403.</param>
    /// <returns>When to retry, or null when the response is not a rate limit.</returns>
    public DateTimeOffset? RecordRefusal(HttpResponseMessage response, string defaultResource, string? errorMessage)
    {
        if (response.StatusCode is not (HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests))
        {
            return null;
        }

        var resource = Header(response, "x-ratelimit-resource") ?? defaultResource;
        var now = timeProvider.GetUtcNow();
        DateTimeOffset? retryAt = null;

        // Secondary limit: GitHub says how long to wait.
        if (response.Headers.RetryAfter is { } retryAfter)
        {
            retryAt = retryAfter.Delta is { } delta ? now + delta : retryAfter.Date;
        }
        // Primary limit used up: wait for the window to reset.
        else if (Header(response, "x-ratelimit-remaining") == "0"
            && long.TryParse(Header(response, "x-ratelimit-reset"), NumberStyles.None, CultureInfo.InvariantCulture, out var reset))
        {
            retryAt = DateTimeOffset.FromUnixTimeSeconds(reset);
        }
        // A 429, or a 403 that says so, without timing headers.
        else if (response.StatusCode == HttpStatusCode.TooManyRequests
            || errorMessage?.Contains("rate limit", StringComparison.OrdinalIgnoreCase) == true)
        {
            retryAt = now + DefaultSecondaryBackoff;
        }

        if (retryAt is null)
        {
            return null; // A real 403: no access.
        }

        return Block(resource, retryAt.Value, now);
    }

    /// <summary>For a rate limit reported in a body (GraphQL): blocks until the known reset, or
    /// for <see cref="DefaultSecondaryBackoff"/> when GitHub gave no reset time.</summary>
    public DateTimeOffset BlockUntilReset(string resource)
    {
        var now = timeProvider.GetUtcNow();
        var reset = _limits.TryGetValue(resource, out var limit) && limit.ResetsAtUtc > now
            ? limit.ResetsAtUtc
            : now + DefaultSecondaryBackoff;
        return Block(resource, reset, now);
    }

    private DateTimeOffset Block(string resource, DateTimeOffset retryAt, DateTimeOffset now)
    {
        // Never wait less than a second, even if the clocks disagree.
        var until = retryAt > now ? retryAt : now + TimeSpan.FromSeconds(1);
        _blockedUntil.AddOrUpdate(resource, until, (_, existing) => existing > until ? existing : until);
        return until;
    }

    private static string? Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;
}
