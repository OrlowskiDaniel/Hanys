namespace Hanys.Web.Realtime;

/// <summary>
/// How many clients are connected to the monitoring hub, so the broadcaster can skip work when
/// nobody is watching. SignalR itself removes closed connections from <c>Clients.All</c>.
/// </summary>
public sealed class MonitoringConnections
{
    private int _count;

    public int Count => Volatile.Read(ref _count);

    internal int Connected() => Interlocked.Increment(ref _count);

    internal int Disconnected() => Interlocked.Decrement(ref _count);
}
