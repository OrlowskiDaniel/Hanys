using Hanys.Application.Features.Monitoring;
using Hanys.Application.Features.ServiceHealth;
using Hanys.Application.Interfaces.Persistence;
using Hanys.Contracts.Responses;
using Hanys.Domain.Entities;
using Microsoft.Extensions.Options;

namespace Hanys.Application.Features.Topology;

/// <summary>
/// The current public topology, built from memory. The node structure (names, kinds, parents,
/// visibility) is read from the database now and then; the status comes live from
/// <see cref="ServiceHealthTracker"/> and <see cref="MonitoringState"/>. So showing the topology
/// to any number of viewers costs no database queries.
/// </summary>
public sealed class TopologyState(
    ServiceHealthTracker checks,
    MonitoringState monitoring,
    IOptionsMonitor<ServiceCheckOptions> definitions,
    TimeProvider timeProvider)
{
    private IReadOnlyList<ServiceNode>? _nodes;

    /// <summary>Re-reads the node structure. Call from a fresh scope; nodes change rarely.</summary>
    public async Task RefreshStructureAsync(IServiceNodeRepository nodes, CancellationToken cancellationToken) =>
        Volatile.Write(ref _nodes, await nodes.ListAsync(cancellationToken));

    public bool IsLoaded => Volatile.Read(ref _nodes) is not null;

    public TopologyResponse GetCurrent() => TopologyBuilder.Build(
        Volatile.Read(ref _nodes),
        checks.GetAll(),
        monitoring.LatestSnapshot,
        monitoring.GetStatus().Health,
        definitions.CurrentValue.Services,
        timeProvider.GetUtcNow());
}
