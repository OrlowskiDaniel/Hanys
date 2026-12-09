using System.Text.RegularExpressions;

namespace Hanys.Infrastructure.GitHub;

public sealed partial class GitHubOptions
{
    public const string SectionName = "GitHub";

    /// <summary>
    /// The account whose repositories are shown. Empty disables the integration: every call then
    /// returns <c>github.not_configured</c> and nothing is sent to GitHub.
    /// </summary>
    public string? Username { get; set; }

    /// <summary>
    /// Optional personal access token. Without one GitHub allows 60 requests an hour per IP and
    /// pinned repositories are unavailable; with one, 5,000 an hour. A fine-grained token with
    /// "Public repositories (read-only)" access is enough. Never put it in appsettings: use
    /// <c>dotnet user-secrets set "GitHub:Token" "..."</c> locally or the <c>GitHub__Token</c>
    /// environment variable in deployment.
    /// </summary>
    public string? Token { get; set; }

    /// <summary>REST base URL. Change only for GitHub Enterprise Server or tests.</summary>
    public Uri ApiBaseUrl { get; set; } = new("https://api.github.com");

    /// <summary>Per-attempt timeout.</summary>
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Upper bound for one call including retries.</summary>
    public TimeSpan TotalTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Retries for transient failures (connection errors, timeouts, 5xx). Rate-limit
    /// responses are never retried: waiting for the reset is the caller's decision.</summary>
    public int MaxRetryAttempts { get; set; } = 2;

    /// <summary>
    /// Requests stop with <c>github.rate_limited</c> once this few remain, keeping a reserve for
    /// other tools sharing the token or IP. 0 uses the limit to the last request.
    /// </summary>
    public int RateLimitReserve { get; set; } = 5;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Username);

    public bool HasToken => !string.IsNullOrWhiteSpace(Token);

    public IEnumerable<string> Validate()
    {
        if (IsConfigured && !UsernamePattern().IsMatch(Username!))
        {
            yield return $"{SectionName}:{nameof(Username)} is not a valid GitHub username.";
        }

        if (Token is { } token && (token.Trim() != token || token.Contains(' ')))
        {
            yield return $"{SectionName}:{nameof(Token)} contains whitespace; check how it was pasted.";
        }

        if (!ApiBaseUrl.IsAbsoluteUri || ApiBaseUrl.Scheme != Uri.UriSchemeHttps && ApiBaseUrl.Scheme != Uri.UriSchemeHttp)
        {
            yield return $"{SectionName}:{nameof(ApiBaseUrl)} must be an absolute http or https URL.";
        }
        else if (HasToken && ApiBaseUrl.Scheme != Uri.UriSchemeHttps && !ApiBaseUrl.IsLoopback)
        {
            yield return $"{SectionName}:{nameof(ApiBaseUrl)} must use https when a token is configured.";
        }

        if (AttemptTimeout <= TimeSpan.Zero)
        {
            yield return $"{SectionName}:{nameof(AttemptTimeout)} must be positive.";
        }

        if (TotalTimeout < AttemptTimeout)
        {
            yield return $"{SectionName}:{nameof(TotalTimeout)} must be at least {nameof(AttemptTimeout)}.";
        }

        if (MaxRetryAttempts is < 1 or > 5)
        {
            yield return $"{SectionName}:{nameof(MaxRetryAttempts)} must be between 1 and 5.";
        }

        if (RateLimitReserve is < 0 or > 100)
        {
            yield return $"{SectionName}:{nameof(RateLimitReserve)} must be between 0 and 100.";
        }
    }

    // GitHub's rules: 1-39 characters, letters, digits and single hyphens, not at either end.
    [GeneratedRegex("^[A-Za-z0-9](?:[A-Za-z0-9]|-(?=[A-Za-z0-9])){0,38}$")]
    private static partial Regex UsernamePattern();
}
