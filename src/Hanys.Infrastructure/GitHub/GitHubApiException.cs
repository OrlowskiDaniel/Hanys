using System.Net;

namespace Hanys.Infrastructure.GitHub;

internal enum GitHubFailure
{
    RateLimited,
    Unauthorized,
    Forbidden,
    NotFound,

    /// <summary>Any other error status (409, 422, 5xx after retries...).</summary>
    Failed,

    /// <summary>GitHub answered 2xx, but not with what the API documents.</summary>
    InvalidResponse
}

/// <summary>GitHub answered, but not with a usable result. The message holds GitHub's own text
/// for the logs; it is never shown to users.</summary>
internal sealed class GitHubApiException(
    GitHubFailure failure,
    HttpStatusCode statusCode,
    string message,
    DateTimeOffset? retryAtUtc = null)
    : Exception($"GitHub request failed ({(int)statusCode} {failure}): {message}")
{
    public GitHubFailure Failure { get; } = failure;

    public HttpStatusCode StatusCode { get; } = statusCode;

    /// <summary>Set for <see cref="GitHubFailure.RateLimited"/>.</summary>
    public DateTimeOffset? RetryAtUtc { get; } = retryAtUtc;
}
