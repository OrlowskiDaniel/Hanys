namespace Hanys.Contracts.Requests;

/// <summary>A window <c>[From, To)</c>.</summary>
/// <param name="From">Defaults to 24 hours before <paramref name="To"/>.</param>
/// <param name="To">Defaults to now.</param>
public sealed record ServiceHistoryRequest(DateTimeOffset? From = null, DateTimeOffset? To = null);
