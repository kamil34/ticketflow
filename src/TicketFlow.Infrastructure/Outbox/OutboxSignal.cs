namespace TicketFlow.Infrastructure.Outbox;

/// <summary>
/// Wakes the outbox relay as soon as PostgreSQL reports a committed outbox row (<see cref="OutboxNotificationListener"/>),
/// so a message doesn't wait for the next polling tick. Several notifications while the relay is busy collapse
/// into one wake-up: the relay drains everything pending anyway.
/// </summary>
public sealed class OutboxSignal : IDisposable
{
    private readonly SemaphoreSlim _signal = new(0, 1);

    public void Notify()
    {
        try
        {
            _signal.Release();
        }
        catch (SemaphoreFullException)
        {
            // Already signalled and not consumed yet - one wake-up is enough.
        }
    }

    /// <summary>Waits for a new-outbox-message notification or the timeout, whichever comes first.</summary>
    /// <returns>true when woken by a notification, false when the timeout (the polling fallback) elapsed.</returns>
    public Task<bool> WaitAsync(TimeSpan timeout, CancellationToken cancellationToken) =>
        _signal.WaitAsync(timeout, cancellationToken);

    public void Dispose() => _signal.Dispose();
}
