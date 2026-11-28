namespace Hanys.Infrastructure.Monitoring.Prometheus;

/// <summary>One series of an instant-query result.</summary>
/// <param name="Value">Null when Prometheus reported NaN or an infinity.</param>
internal sealed record PrometheusSample(
    IReadOnlyDictionary<string, string> Labels,
    DateTimeOffset Timestamp,
    double? Value)
{
    public string MetricName => Label("__name__") ?? string.Empty;

    /// <summary>The label's value, or null when it's missing or empty (Prometheus treats them the same).</summary>
    public string? Label(string name) =>
        Labels.TryGetValue(name, out var value) && value.Length > 0 ? value : null;
}
