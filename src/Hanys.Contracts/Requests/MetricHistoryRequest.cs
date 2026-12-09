namespace Hanys.Contracts.Requests;

/// <summary>A half-open time window <c>[From, To)</c>.</summary>
/// <param name="From">Defaults to one hour before <paramref name="To"/>.</param>
/// <param name="To">Defaults to now.</param>
public sealed record MetricHistoryRequest(DateTimeOffset? From = null, DateTimeOffset? To = null);
