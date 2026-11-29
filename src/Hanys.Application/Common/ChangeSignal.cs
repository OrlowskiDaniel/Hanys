namespace Hanys.Application.Common;

/// <summary>
/// A version number readers can wait on: "tell me when something changed after version N".
/// Lets background broadcasters react the moment state changes, without polling it.
/// Thread-safe.
/// </summary>
public sealed class ChangeSignal(TimeProvider timeProvider)
{
    private readonly Lock _gate = new();
    private long _version;
    private TaskCompletionSource _changed = NewSignal();

    public long Version
    {
        get { lock (_gate) { return _version; } }
    }

    /// <summary>Marks a change and wakes every waiter.</summary>
    public void Signal()
    {
        TaskCompletionSource previous;
        lock (_gate)
        {
            _version++;
            previous = _changed;
            _changed = NewSignal();
        }

        previous.TrySetResult();
    }

    /// <returns>True when a change happened after <paramref name="knownVersion"/>; false when
    /// <paramref name="timeout"/> passed first.</returns>
    public async Task<bool> WaitForChangeAsync(long knownVersion, TimeSpan timeout, CancellationToken cancellationToken)
    {
        Task changed;
        lock (_gate)
        {
            if (_version != knownVersion)
            {
                return true;
            }

            changed = _changed.Task;
        }

        try
        {
            await changed.WaitAsync(timeout, timeProvider, cancellationToken);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    // RunContinuationsAsynchronously: waiters must not resume on the thread that signalled.
    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
