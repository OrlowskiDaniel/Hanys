using Hanys.Application.Features.Topology;
using Hanys.Contracts.Responses;

namespace Hanys.Web.Realtime;

/// <summary>Live topology for the topology page, published by <see cref="TopologyBroadcaster"/>.</summary>
public interface ITopologyUpdates : IUpdateChannel<TopologyResponse>;

internal sealed class TopologyUpdates(TopologyState topology, ILogger<TopologyUpdates> logger)
    : UpdateChannel<TopologyResponse>(logger), ITopologyUpdates
{
    public override TopologyResponse GetCurrent() => topology.GetCurrent();
}
