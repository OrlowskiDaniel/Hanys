using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Hanys.Infrastructure.Monitoring.Prometheus;

/// <summary>
/// Minimal typed client for the Prometheus HTTP API. Its HttpClient comes from
/// IHttpClientFactory with the base address and a resilience pipeline (timeouts, retries,
/// circuit breaker) configured in DependencyInjection.
/// </summary>
internal sealed partial class PrometheusClient(HttpClient httpClient, ILogger<PrometheusClient> logger)
{
    /// <summary>Runs an instant query and returns its vector result.</summary>
    /// <remarks>
    /// GET rather than POST: the queries are short, and the resilience pipeline only retries
    /// methods that are safe to repeat.
    /// </remarks>
    /// <exception cref="HttpRequestException">Prometheus couldn't be reached.</exception>
    /// <exception cref="PrometheusQueryException">Prometheus returned an error or an unexpected result.</exception>
    public async Task<IReadOnlyList<PrometheusSample>> QueryAsync(string promQl, CancellationToken cancellationToken)
    {
        using var response = await httpClient.GetAsync(
            "api/v1/query?query=" + Uri.EscapeDataString(promQl), cancellationToken);

        // Prometheus also uses its JSON envelope for errors (400 bad_data, 422 execution, 503 ...).
        PrometheusResponse? body;
        try
        {
            body = await response.Content.ReadFromJsonAsync(PrometheusJsonContext.Default.PrometheusResponse, cancellationToken);
        }
        catch (JsonException) when (!response.IsSuccessStatusCode)
        {
            body = null; // e.g. an HTML error page from a proxy in front of Prometheus.
        }

        if (!response.IsSuccessStatusCode || body is not { Status: "success" })
        {
            throw new PrometheusQueryException(
                response.StatusCode, body?.ErrorType, body?.Error ?? response.ReasonPhrase ?? "no error message");
        }

        if (body.Data is not { ResultType: "vector" } data)
        {
            throw new PrometheusQueryException(
                response.StatusCode, "unexpected_result", $"Expected a vector, got '{body.Data?.ResultType}'.");
        }

        foreach (var warning in body.Warnings ?? [])
        {
            LogQueryWarning(promQl, warning);
        }

        return data.Result.Select(ToSample).ToList();
    }

    private static PrometheusSample ToSample(PrometheusVectorResult result)
    {
        if (result.Value is not [{ ValueKind: JsonValueKind.Number } time, { ValueKind: JsonValueKind.String } value])
        {
            throw new PrometheusQueryException(System.Net.HttpStatusCode.OK, "unexpected_result", "Malformed sample value.");
        }

        var timestamp = DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(time.GetDouble() * 1000));
        var parsed = double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            && double.IsFinite(number)
                ? number
                : (double?)null;

        return new PrometheusSample(result.Metric, timestamp, parsed);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Prometheus returned a warning for query {Query}: {Warning}")]
    private partial void LogQueryWarning(string query, string warning);
}
