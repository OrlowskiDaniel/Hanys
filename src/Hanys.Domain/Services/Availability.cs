using Hanys.Domain.Entities;
using Hanys.Domain.Enums;

namespace Hanys.Domain.Services;

/// <summary>Time spent in each state within a window.</summary>
/// <param name="Up">Healthy or Degraded: the service answered (a slow answer is still an answer).</param>
/// <param name="Down">Unavailable.</param>
/// <param name="Unknown">Not checked yet, or monitoring wasn't running. Excluded from the ratio.</param>
public sealed record AvailabilityResult(TimeSpan Up, TimeSpan Down, TimeSpan Unknown)
{
    /// <summary>Up / (Up + Down), 0-1. Null when nothing was known in the window.</summary>
    public double? Ratio => Up + Down == TimeSpan.Zero ? null : Up / (Up + Down);
}

/// <summary>
/// Availability from status transitions, weighted by time: one failed check doesn't count the
/// same as an hour-long outage.
/// </summary>
public static class Availability
{
    /// <param name="statusAtStart">The status in force at <paramref name="fromUtc"/>, i.e. the
    /// target of the last change before the window (Unknown if there was none).</param>
    /// <param name="changes">Transitions inside the window. Order doesn't matter.</param>
    public static AvailabilityResult Calculate(
        ServiceStatus statusAtStart,
        IEnumerable<ServiceStatusChange> changes,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc)
    {
        if (toUtc <= fromUtc)
        {
            return new AvailabilityResult(TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero);
        }

        TimeSpan up = TimeSpan.Zero, down = TimeSpan.Zero, unknown = TimeSpan.Zero;
        var status = statusAtStart;
        var since = fromUtc;

        foreach (var change in changes
                     .Where(change => change.ChangedAtUtc > fromUtc && change.ChangedAtUtc < toUtc)
                     .OrderBy(change => change.ChangedAtUtc))
        {
            Add(status, change.ChangedAtUtc - since);
            status = change.ToStatus;
            since = change.ChangedAtUtc;
        }

        Add(status, toUtc - since);
        return new AvailabilityResult(up, down, unknown);

        void Add(ServiceStatus state, TimeSpan duration)
        {
            switch (state)
            {
                case ServiceStatus.Healthy or ServiceStatus.Degraded: up += duration; break;
                case ServiceStatus.Unavailable: down += duration; break;
                default: unknown += duration; break;
            }
        }
    }
}
