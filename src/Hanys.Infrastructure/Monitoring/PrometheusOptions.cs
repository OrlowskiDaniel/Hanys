namespace Hanys.Infrastructure.Monitoring;

public sealed class PrometheusOptions
{
    public const string SectionName = "Monitoring:Prometheus";

    /// <summary>
    /// Prometheus base URL. <c>http://127.0.0.1:9090</c> when the app runs on the host;
    /// <c>http://prometheus:9090</c> when it runs inside the Compose network.
    /// </summary>
    /// <remarks>
    /// 127.0.0.1 rather than localhost: Docker publishes the port on IPv4 only, and localhost
    /// tries IPv6 (::1) first. On Windows that refused attempt costs about 2s per new connection.
    /// </remarks>
    public Uri BaseUrl { get; set; } = new("http://127.0.0.1:9090");

    /// <summary>
    /// Per-attempt timeout. Instant queries over recording rules answer in milliseconds, so 2s is
    /// generous. It also caps slow connection failures: on Windows a refused TCP connect takes
    /// about 4s, because the OS retries it.
    /// </summary>
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Upper bound for one call including retries. Keeps the worst case well inside the 15s
    /// scrape and poll interval, so a down Prometheus never stalls a dashboard update.
    /// </summary>
    public TimeSpan TotalTimeout { get; set; } = TimeSpan.FromSeconds(6);

    /// <summary>
    /// Retries for transient failures (connection errors, timeouts, 5xx, 429). The resilience
    /// library requires at least 1.
    /// </summary>
    public int MaxRetryAttempts { get; set; } = 2;

    public IEnumerable<string> Validate()
    {
        if (!BaseUrl.IsAbsoluteUri || (BaseUrl.Scheme != Uri.UriSchemeHttp && BaseUrl.Scheme != Uri.UriSchemeHttps))
        {
            yield return $"{SectionName}:{nameof(BaseUrl)} must be an absolute http or https URL.";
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
    }
}
