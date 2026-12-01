using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;

namespace Hanys.Infrastructure.GitHub;

/// <summary>A successful REST response.</summary>
/// <param name="Value">Null for 202 Accepted and 204 No Content.</param>
/// <param name="NextPage">The <c>rel="next"</c> link, when there are more pages.</param>
internal sealed record GitHubResponse<T>(HttpStatusCode StatusCode, T? Value, Uri? NextPage);

/// <summary>
/// Minimal typed client for the GitHub REST and GraphQL APIs. Its HttpClient comes from
/// IHttpClientFactory with the base address, headers, token and a resilience pipeline configured
/// in DependencyInjection. Every response updates <see cref="GitHubRateLimiter"/>, and requests
/// the limiter knows would be refused are not sent.
/// </summary>
internal sealed partial class GitHubClient(HttpClient httpClient, GitHubRateLimiter rateLimiter, GitHubResponseCache cache)
{
    internal const string RestResource = "core";
    internal const string GraphQlResource = "graphql";

    /// <exception cref="HttpRequestException">GitHub couldn't be reached.</exception>
    /// <exception cref="GitHubApiException">GitHub refused the request or answered unexpectedly.</exception>
    public async Task<GitHubResponse<T>> GetAsync<T>(string pathOrUrl, JsonTypeInfo<T> type, CancellationToken cancellationToken)
    {
        var uri = ToApiUri(pathOrUrl);
        ThrowIfRateLimited(RestResource);

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);

        // Conditional request: an unchanged resource costs no rate limit (when authenticated) and no body.
        var cached = cache.Get(uri);
        if (cached is not null)
        {
            request.Headers.IfNoneMatch.Add(cached.ETag);
        }

        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        rateLimiter.Record(response, RestResource);

        if (response.StatusCode == HttpStatusCode.NotModified && cached is not null)
        {
            return new GitHubResponse<T>(HttpStatusCode.OK, Deserialize(cached.Body, type), cached.NextPage);
        }

        if (!response.IsSuccessStatusCode)
        {
            throw await ToExceptionAsync(response, RestResource, cancellationToken);
        }

        if (response.StatusCode is HttpStatusCode.Accepted or HttpStatusCode.NoContent)
        {
            return new GitHubResponse<T>(response.StatusCode, default, null);
        }

        var body = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        var value = Deserialize(body, type);
        var next = NextPageLink(response);

        if (response.Headers.ETag is { } etag)
        {
            cache.Set(uri, new GitHubCachedResponse(etag, body, next));
        }

        return new GitHubResponse<T>(response.StatusCode, value, next);
    }

    /// <exception cref="HttpRequestException">GitHub couldn't be reached.</exception>
    /// <exception cref="GitHubApiException">GitHub refused the query or returned errors.</exception>
    public async Task<T> QueryGraphQlAsync<T>(
        string query,
        IReadOnlyDictionary<string, string> variables,
        JsonTypeInfo<GraphQlResponse<T>> type,
        CancellationToken cancellationToken)
        where T : class
    {
        ThrowIfRateLimited(GraphQlResource);

        // POST, so the resilience pipeline won't retry it; the query is read-only, but a retry
        // after a timeout would still spend rate limit on a query that probably timed out again.
        using var response = await httpClient.PostAsJsonAsync(
            "graphql", new GraphQlRequest(query, variables), GitHubGraphQlJsonContext.Default.GraphQlRequest, cancellationToken);
        rateLimiter.Record(response, GraphQlResource);

        if (!response.IsSuccessStatusCode)
        {
            throw await ToExceptionAsync(response, GraphQlResource, cancellationToken);
        }

        var body = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        var result = Deserialize(body, type);

        // GraphQL reports most problems as 200 with an "errors" array.
        if (result.Errors is [var error, ..])
        {
            var failure = error.Type switch
            {
                "NOT_FOUND" => GitHubFailure.NotFound,
                "FORBIDDEN" => GitHubFailure.Forbidden,
                "RATE_LIMITED" => GitHubFailure.RateLimited,
                _ => GitHubFailure.Failed
            };

            var retryAt = failure == GitHubFailure.RateLimited ? rateLimiter.BlockUntilReset(GraphQlResource) : (DateTimeOffset?)null;

            throw new GitHubApiException(failure, response.StatusCode, error.Message ?? error.Type ?? "GraphQL error", retryAt);
        }

        return result.Data ?? throw new GitHubApiException(
            GitHubFailure.InvalidResponse, response.StatusCode, "GraphQL response had neither data nor errors.");
    }

    private void ThrowIfRateLimited(string resource)
    {
        if (rateLimiter.RetryAt(resource) is { } retryAt)
        {
            throw new GitHubApiException(
                GitHubFailure.RateLimited, HttpStatusCode.TooManyRequests, "Not sent: the rate limit is used up.", retryAt);
        }
    }

    /// <summary>
    /// Resolves a path against the API base address. Absolute URLs (pagination links) must point
    /// at the same host, so the token is never sent anywhere else.
    /// </summary>
    private Uri ToApiUri(string pathOrUrl)
    {
        var baseAddress = httpClient.BaseAddress!;
        var uri = new Uri(baseAddress, pathOrUrl);

        if (Uri.Compare(uri, baseAddress, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) != 0)
        {
            throw new GitHubApiException(GitHubFailure.InvalidResponse, HttpStatusCode.OK, $"Refusing to follow a link to another host: {uri.Host}");
        }

        return uri;
    }

    private static T Deserialize<T>(byte[] body, JsonTypeInfo<T> type)
    {
        try
        {
            return JsonSerializer.Deserialize(body, type)
                ?? throw new GitHubApiException(GitHubFailure.InvalidResponse, HttpStatusCode.OK, "The response body was null.");
        }
        catch (JsonException exception)
        {
            throw new GitHubApiException(GitHubFailure.InvalidResponse, HttpStatusCode.OK, "The response was not the expected JSON: " + exception.Message);
        }
    }

    private async Task<GitHubApiException> ToExceptionAsync(HttpResponseMessage response, string resource, CancellationToken cancellationToken)
    {
        string? message = null;
        try
        {
            var error = await response.Content.ReadFromJsonAsync(GitHubRestJsonContext.Default.GitHubErrorDto, cancellationToken);
            message = error?.Message;
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            // Not GitHub's JSON error body, e.g. an HTML page from a proxy.
        }

        if (rateLimiter.RecordRefusal(response, resource, message) is { } retryAt)
        {
            return new GitHubApiException(GitHubFailure.RateLimited, response.StatusCode, message ?? "Rate limited.", retryAt);
        }

        var failure = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => GitHubFailure.Unauthorized,
            HttpStatusCode.Forbidden => GitHubFailure.Forbidden,
            HttpStatusCode.NotFound => GitHubFailure.NotFound,
            _ => GitHubFailure.Failed
        };

        return new GitHubApiException(failure, response.StatusCode, message ?? response.ReasonPhrase ?? "No error message.");
    }

    private static Uri? NextPageLink(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Link", out var values))
        {
            return null;
        }

        // Link: <https://api.github.com/user/1/repos?page=2>; rel="next", <...>; rel="last"
        foreach (var value in values)
        {
            foreach (Match match in LinkPattern().Matches(value))
            {
                if (match.Groups["rel"].Value == "next" && Uri.TryCreate(match.Groups["url"].Value, UriKind.Absolute, out var next))
                {
                    return next;
                }
            }
        }

        return null;
    }

    [GeneratedRegex("""<(?<url>[^>]+)>\s*;\s*rel="(?<rel>[^"]+)"\s*""")]
    private static partial Regex LinkPattern();
}

internal sealed record GitHubCachedResponse(EntityTagHeaderValue ETag, byte[] Body, Uri? NextPage);

/// <summary>
/// The last 200 response per URL with its ETag (singleton), for conditional requests. GitHub
/// doesn't count a 304 Not Modified against the rate limit when the request is authenticated.
/// </summary>
internal sealed class GitHubResponseCache
{
    /// <summary>Repositories x a few endpoints each; plenty for one account.</summary>
    internal const int MaxEntries = 500;

    private readonly ConcurrentDictionary<Uri, GitHubCachedResponse> _entries = new();

    public GitHubCachedResponse? Get(Uri uri) => _entries.GetValueOrDefault(uri);

    public void Set(Uri uri, GitHubCachedResponse response)
    {
        // Crude but bounded: the cache only saves rate limit, so starting over costs little.
        if (_entries.Count >= MaxEntries && !_entries.ContainsKey(uri))
        {
            _entries.Clear();
        }

        _entries[uri] = response;
    }
}
