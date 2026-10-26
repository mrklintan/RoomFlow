namespace RoomFlow.Application;

/// <summary>A single scan's revocable permission to apply queued observation updates.</summary>
public sealed class DiscoveryDelivery
{
    private readonly object _sync = new();
    private bool _active = true;
    public CancellationToken CancellationToken { get; }

    internal DiscoveryDelivery(CancellationToken cancellationToken) => CancellationToken = cancellationToken;

    /// <summary>
    /// Call on the destination thread, after any asynchronous wait. The mutation must be short and
    /// synchronous: never wait, perform I/O, or call controller commands while holding this permission.
    /// Revocation waits only for a mutation already executing, never for a queued delivery.
    /// </summary>
    public bool TryApply(Action mutation)
    {
        ArgumentNullException.ThrowIfNull(mutation);
        lock (_sync)
        {
            if (!_active || CancellationToken.IsCancellationRequested) return false;
            mutation();
            return true;
        }
    }

    internal void Revoke() { lock (_sync) _active = false; }
}
