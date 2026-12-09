using Hanys.Domain.Common;
using Hanys.Domain.Enums;

namespace Hanys.Domain.Entities;

/// <summary>
/// One status transition of a <see cref="ServiceNode"/>. History stores transitions, not every
/// check: a service checked every 30 s for a month is a handful of rows, and availability can
/// still be computed exactly from them.
/// </summary>
public sealed class ServiceStatusChange
{
    public const int ReasonMaxLength = 64;

    private ServiceStatusChange()
    {
        // Required by EF Core.
    }

    public long Id { get; private set; }

    public Guid ServiceNodeId { get; private set; }

    public ServiceStatus FromStatus { get; private set; }

    public ServiceStatus ToStatus { get; private set; }

    public DateTimeOffset ChangedAtUtc { get; private set; }

    /// <summary>
    /// A short, stable code such as <c>ok</c>, <c>slow</c>, <c>timeout</c> or <c>http_503</c>.
    /// Never raw error text, which can contain internal hostnames or addresses.
    /// </summary>
    public string? Reason { get; private set; }

    internal static ServiceStatusChange Create(
        Guid serviceNodeId, ServiceStatus from, ServiceStatus to, DateTimeOffset changedAtUtc, string? reason) => new()
        {
            ServiceNodeId = Guard.NotEmpty(serviceNodeId, "Service node id"),
            FromStatus = from,
            ToStatus = to,
            ChangedAtUtc = Guard.Utc(changedAtUtc, nameof(changedAtUtc)),
            Reason = Guard.OptionalText(reason, ReasonMaxLength, "Status change reason")
        };
}
