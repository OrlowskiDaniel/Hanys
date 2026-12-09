namespace Hanys.Contracts.Realtime;

/// <summary>
/// The live monitoring channel. Clients connect to <see cref="Path"/> and listen for
/// <see cref="IMonitoringClient.MonitoringUpdated"/>. The hub is read-only: it has no methods
/// clients can call.
/// </summary>
public static class MonitoringHubContract
{
    public const string Path = "/hubs/monitoring";

    /// <summary>The event name on the wire, for non-.NET clients such as the JavaScript client.</summary>
    public const string MonitoringUpdatedEvent = nameof(IMonitoringClient.MonitoringUpdated);
}

/// <summary>Events the server sends to monitoring clients.</summary>
public interface IMonitoringClient
{
    /// <summary>
    /// Sent once on connect (the current state, so nobody waits for the next poll), then whenever
    /// new metrics arrive or the status changes, for example when data becomes stale.
    /// </summary>
    Task MonitoringUpdated(MonitoringUpdate update);
}
