namespace Hanys.Contracts.Responses;

/// <param name="Points">Snapshots recorded in <c>[FromUtc, ToUtc)</c>, oldest first.</param>
public sealed record MetricHistoryResponse(
    string NodeSlug,
    DateTimeOffset FromUtc,
    DateTimeOffset ToUtc,
    IReadOnlyList<MetricSnapshotResponse> Points);
