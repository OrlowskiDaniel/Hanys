using Hanys.Application.Features.Monitoring;
using Hanys.Contracts.Realtime;
using Microsoft.AspNetCore.SignalR;

namespace Hanys.Web.Realtime;

/// <summary>
/// Live monitoring for the public dashboard, at <see cref="MonitoringHubContract.Path"/>.
/// It's read-only and push-only: there are no methods clients can call, so the only thing a
/// client can do is listen. Updates come from <see cref="MonitoringBroadcaster"/>.
/// </summary>
internal sealed partial class MonitoringHub(
    IPublicMonitoringFeed feed,
    MonitoringConnections connections,
    ILogger<MonitoringHub> logger) : Hub<IMonitoringClient>
{
    public override async Task OnConnectedAsync()
    {
        var count = connections.Connected();
        LogConnected(Context.ConnectionId, count);

        // Send the current state straight away. A new or reconnecting client sees data now,
        // not up to a poll interval later.
        await Clients.Caller.MonitoringUpdated(feed.GetCurrent());
        await base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        var count = connections.Disconnected();

        // Browsers close tabs, laptops sleep and networks drop all the time: an abnormal
        // disconnect is normal here, so log it quietly. SignalR has already removed the
        // connection from Clients.All, so no cleanup is needed.
        if (exception is null)
        {
            LogDisconnected(Context.ConnectionId, count);
        }
        else
        {
            LogConnectionLost(exception, Context.ConnectionId, count);
        }

        return base.OnDisconnectedAsync(exception);
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Monitoring client {ConnectionId} connected ({Count} connected)")]
    private partial void LogConnected(string connectionId, int count);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Monitoring client {ConnectionId} disconnected ({Count} connected)")]
    private partial void LogDisconnected(string connectionId, int count);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Monitoring client {ConnectionId} connection lost ({Count} connected)")]
    private partial void LogConnectionLost(Exception exception, string connectionId, int count);
}
