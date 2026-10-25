using RoomFlow.Core;

namespace RoomFlow.Application;

public enum DiscoveryRunState { Paused, Running, Completed, Faulted, Closed }

/// <summary>Owns discovery only. Pausing disposes its listeners; no audio/session service is referenced.</summary>
public sealed class ReceiverDiscoveryController(IReceiverDiscovery discovery,
    Func<DiscoveryChange, DiscoveryDelivery, Task> onChange,
    Func<DiscoveryDelivery, Task>? onNewObservation = null, TimeProvider? timeProvider = null) : IAsyncDisposable
{
    public static TimeSpan ScanDuration { get; } = TimeSpan.FromSeconds(60);
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private CancellationTokenSource? _cancel;
    private Task _run = Task.CompletedTask;
    private bool _stopRequested;
    private int _state = (int)DiscoveryRunState.Paused;
    public DiscoveryRunState State => (DiscoveryRunState)Volatile.Read(ref _state);

    public async Task ResumeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(State == DiscoveryRunState.Closed, this);
            if (State == DiscoveryRunState.Running) return;
            await StartRunAsync().ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    public async Task ToggleAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(State == DiscoveryRunState.Closed, this);
            if (State == DiscoveryRunState.Running)
            {
                await StopRunAsync().ConfigureAwait(false);
                Volatile.Write(ref _state, (int)DiscoveryRunState.Paused);
            }
            else await StartRunAsync().ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private async Task StartRunAsync()
    {
        await StopRunAsync().ConfigureAwait(false);
        _stopRequested = false;
        _cancel = new(ScanDuration, _time);
        Volatile.Write(ref _state, (int)DiscoveryRunState.Running);
        // Queued UI initialization belongs to the run, not to the command gate. Pause/Close must
        // be able to cancel it even before discovery has opened a transport.
        _run = ConsumeAsync(new DiscoveryDelivery(_cancel.Token));
    }

    public async Task PauseAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (State == DiscoveryRunState.Closed) return;
            await StopRunAsync().ConfigureAwait(false);
            Volatile.Write(ref _state, (int)DiscoveryRunState.Paused);
        }
        finally { _gate.Release(); }
    }

    private async Task ConsumeAsync(DiscoveryDelivery delivery)
    {
        var token = delivery.CancellationToken;
        try
        {
            if (onNewObservation is not null)
                await DeliverAsync(onNewObservation(delivery), token).ConfigureAwait(false);
            await foreach (var change in discovery.WatchAsync(token).ConfigureAwait(false))
            {
                token.ThrowIfCancellationRequested();
                await DeliverAsync(onChange(change, delivery), token).ConfigureAwait(false);
            }
            if (!token.IsCancellationRequested) Volatile.Write(ref _state, (int)DiscoveryRunState.Faulted);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception)
        {
            // No peer-provided exception text enters UI/export. Explicit opening can retry discovery.
            Volatile.Write(ref _state, (int)DiscoveryRunState.Faulted);
        }
        finally
        {
            // Also reject queued writes on natural completion/fault, where the token may not be
            // cancelled. No subsequent run starts until this run and its iterator have finished.
            delivery.Revoke();
            if (token.IsCancellationRequested && !Volatile.Read(ref _stopRequested))
                Volatile.Write(ref _state, (int)DiscoveryRunState.Completed);
        }
    }

    private static async Task DeliverAsync(Task pending, CancellationToken token)
    {
        try { await pending.WaitAsync(token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // A subscriber may finish/fault after cancellation. Observe that fault without making
            // transport cleanup wait for it. Subscribers must guard all effects with TryApply.
            _ = pending.ContinueWith(static task => { _ = task.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            throw;
        }
    }

    private async Task StopRunAsync()
    {
        if (_cancel is null) return;
        Volatile.Write(ref _stopRequested, true);
        await _cancel.CancelAsync().ConfigureAwait(false);
        await _run.ConfigureAwait(false); // Iterator disposal closes both sockets before pause completes.
        _cancel.Dispose(); _cancel = null;
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (State == DiscoveryRunState.Closed) return;
            await StopRunAsync().ConfigureAwait(false);
            Volatile.Write(ref _state, (int)DiscoveryRunState.Closed);
        }
        finally { _gate.Release(); }
    }
}
