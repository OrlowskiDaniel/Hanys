using Hanys.Application.Features.Monitoring;
using Hanys.Contracts.Realtime;

namespace Hanys.Web.Realtime;

/// <summary>
/// Live monitoring updates for Blazor components, in-process. Components run on the server
/// (Interactive Server), so they subscribe here instead of opening a SignalR client back to the
/// app's own hub; their changes reach the browser over Blazor's own SignalR circuit. Updates are
/// the same sanitized <see cref="MonitoringUpdate"/>s the hub sends, published at the same moments.
/// </summary>
public interface ILiveMonitoringUpdates
{
    /// <summary>The current state, for the first render.</summary>
    MonitoringUpdate GetCurrent();

    /// <summary>Calls <paramref name="onUpdate"/> on every change. Dispose the result to stop,
    /// which components do when their circuit closes.</summary>
    IDisposable Subscribe(Func<MonitoringUpdate, Task> onUpdate);
}

internal sealed partial class LiveMonitoringUpdates(
    IPublicMonitoringFeed feed,
    ILogger<LiveMonitoringUpdates> logger) : ILiveMonitoringUpdates
{
    private readonly Lock _gate = new();
    private readonly List<Func<MonitoringUpdate, Task>> _subscribers = [];

    public int SubscriberCount
    {
        get { lock (_gate) { return _subscribers.Count; } }
    }

    public MonitoringUpdate GetCurrent() => feed.GetCurrent();

    public IDisposable Subscribe(Func<MonitoringUpdate, Task> onUpdate)
    {
        ArgumentNullException.ThrowIfNull(onUpdate);
        lock (_gate)
        {
            _subscribers.Add(onUpdate);
        }

        return new Subscription(this, onUpdate);
    }

    /// <summary>Delivers to every subscriber in parallel. One failing subscriber (for example a
    /// circuit that is closing) never stops the others from getting the update.</summary>
    public Task PublishAsync(MonitoringUpdate update)
    {
        Func<MonitoringUpdate, Task>[] subscribers;
        lock (_gate)
        {
            subscribers = [.. _subscribers];
        }

        return Task.WhenAll(subscribers.Select(subscriber => DeliverAsync(subscriber, update)));
    }

    private async Task DeliverAsync(Func<MonitoringUpdate, Task> subscriber, MonitoringUpdate update)
    {
        try
        {
            await subscriber(update);
        }
        catch (Exception exception)
        {
            // Typically ObjectDisposedException from a circuit that closed between snapshot and delivery.
            LogDeliveryFailed(exception);
        }
    }

    private void Unsubscribe(Func<MonitoringUpdate, Task> onUpdate)
    {
        lock (_gate)
        {
            _subscribers.Remove(onUpdate);
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "A live monitoring subscriber failed to handle an update")]
    private partial void LogDeliveryFailed(Exception exception);

    private sealed class Subscription(LiveMonitoringUpdates owner, Func<MonitoringUpdate, Task> onUpdate) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                owner.Unsubscribe(onUpdate);
            }
        }
    }
}
