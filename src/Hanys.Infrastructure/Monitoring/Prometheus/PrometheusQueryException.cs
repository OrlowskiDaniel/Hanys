using System.Net;

namespace Hanys.Infrastructure.Monitoring.Prometheus;

/// <summary>Prometheus answered, but not with a usable result (an API error or an unexpected shape).</summary>
internal sealed class PrometheusQueryException(HttpStatusCode statusCode, string? errorType, string message)
    : Exception($"Prometheus query failed ({(int)statusCode} {errorType ?? "unknown"}): {message}")
{
    public HttpStatusCode StatusCode { get; } = statusCode;

    /// <summary>Prometheus's own error type, such as <c>bad_data</c> or <c>timeout</c>.</summary>
    public string? ErrorType { get; } = errorType;
}
