namespace Hanys.Contracts.Responses;

/// <summary>A service's status history and availability over a window.</summary>
/// <param name="AvailabilityPercent">Time answering (Healthy or Degraded) divided by time known
/// (answering or Unavailable), 0-100. Null when nothing was known in the window.</param>
/// <param name="UnknownSeconds">Time not yet checked or not monitored; excluded from the percentage.</param>
/// <param name="Changes">Status transitions in the window, oldest first.</param>
public sealed record ServiceStatusHistoryResponse(
    string Slug,
    DateTimeOffset FromUtc,
    DateTimeOffset ToUtc,
    string StatusAtStart,
    double? AvailabilityPercent,
    long UpSeconds,
    long DownSeconds,
    long UnknownSeconds,
    IReadOnlyList<ServiceStatusChangeResponse> Changes);

/// <param name="Reason">A short code such as <c>ok</c>, <c>slow</c>, <c>timeout</c> or <c>http_503</c>.</param>
public sealed record ServiceStatusChangeResponse(string From, string To, DateTimeOffset ChangedAtUtc, string? Reason);
