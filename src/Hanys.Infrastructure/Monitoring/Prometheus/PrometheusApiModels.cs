using System.Text.Json;
using System.Text.Json.Serialization;

namespace Hanys.Infrastructure.Monitoring.Prometheus;

// Wire format of the Prometheus HTTP API (https://prometheus.io/docs/prometheus/latest/querying/api/).
// Only the fields Hanys reads are modelled. Errors use the same envelope, with
// status "error", errorType and error.

internal sealed record PrometheusResponse(
    string Status,
    PrometheusData? Data,
    string? ErrorType,
    string? Error,
    IReadOnlyList<string>? Warnings);

internal sealed record PrometheusData(string ResultType, IReadOnlyList<PrometheusVectorResult> Result);

/// <param name="Value">A two-element array: [unix seconds as a number, sample value as a string].
/// The value is a string because it can be "NaN", "+Inf" or "-Inf".</param>
internal sealed record PrometheusVectorResult(IReadOnlyDictionary<string, string> Metric, JsonElement[] Value);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(PrometheusResponse))]
internal sealed partial class PrometheusJsonContext : JsonSerializerContext;
