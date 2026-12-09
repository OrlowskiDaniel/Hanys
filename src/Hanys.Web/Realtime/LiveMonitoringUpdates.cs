using Hanys.Application.Features.Monitoring;
using Hanys.Contracts.Realtime;

namespace Hanys.Web.Realtime;

/// <summary>
/// Live monitoring updates for the dashboard page: the same sanitized
/// <see cref="MonitoringUpdate"/>s the hub sends, published at the same moments by
/// <see cref="MonitoringBroadcaster"/>.
/// </summary>
public interface ILiveMonitoringUpdates : IUpdateChannel<MonitoringUpdate>;

internal sealed class LiveMonitoringUpdates(IPublicMonitoringFeed feed, ILogger<LiveMonitoringUpdates> logger)
    : UpdateChannel<MonitoringUpdate>(logger), ILiveMonitoringUpdates
{
    public override MonitoringUpdate GetCurrent() => feed.GetCurrent();
}
