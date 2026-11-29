namespace Hanys.Web.Realtime;

/// <summary>
/// In-process publish/subscribe for live pages. Blazor components run on the server, so they
/// subscribe here instead of opening a SignalR client back to the app; their re-renders reach the
/// browser over Blazor's own SignalR circuit.
/// </summary>
public interface IUpdateChannel<T>
{
    /// <summary>The current value, for the first render.</summary>
    T GetCurrent();

    /// <summary>Calls <paramref name="onUpdate"/> on every published change. Dispose the result to
    /// stop, which components do when the page is left or the circuit closes.</summary>
    IDisposable Subscribe(Func<T, Task> onUpdate);
}

internal abstract partial class UpdateChannel<T>(ILogger logger) : IUpdateChannel<T>
{
    private readonly Lock _gate = new();
    private readonly List<Func<T, Task>> _subscribers = [];

    public int SubscriberCount
    {
        get { lock (_gate) { return _subscribers.Count; } }
    }

    public abstract T GetCurrent();

    public IDisposable Subscribe(Func<T, Task> onUpdate)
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
    public Task PublishAsync(T update)
    {
        Func<T, Task>[] subscribers;
        lock (_gate)
        {
            subscribers = [.. _subscribers];
        }

        return Task.WhenAll(subscribers.Select(subscriber => DeliverAsync(subscriber, update)));
    }

    private async Task DeliverAsync(Func<T, Task> subscriber, T update)
    {
        try
        {
            await subscriber(update);
        }
        catch (Exception exception)
        {
            // Typically ObjectDisposedException from a circuit that closed between snapshot and delivery.
            LogDeliveryFailed(exception, typeof(T).Name);
        }
    }

    private void Unsubscribe(Func<T, Task> onUpdate)
    {
        lock (_gate)
        {
            _subscribers.Remove(onUpdate);
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "A live {Update} subscriber failed to handle an update")]
    private partial void LogDeliveryFailed(Exception exception, string update);

    private sealed class Subscription(UpdateChannel<T> owner, Func<T, Task> onUpdate) : IDisposable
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
