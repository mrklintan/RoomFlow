using RoomFlow.Core;

namespace RoomFlow.Application;

public enum DiscoveryRunState { Paused, Running, Completed, Faulted, Closed }

/// <summary>Owns discovery only. Pausing disposes its listeners; no audio/session service is referenced.</summary>
public sealed class ReceiverDiscoveryController(IReceiverDiscovery discovery,
    Func<DiscoveryChange, Task> onChange, Func<Task>? onNewObservation = null, TimeProvider? timeProvider = null) : IAsyncDisposable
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
        if (onNewObservation is not null) await onNewObservation().ConfigureAwait(false);
        _stopRequested = false;
        _cancel = new(ScanDuration, _time);
        Volatile.Write(ref _state, (int)DiscoveryRunState.Running);
        _run = ConsumeAsync(_cancel.Token);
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

    private async Task ConsumeAsync(CancellationToken token)
    {
        try
        {
            await foreach (var change in discovery.WatchAsync(token).ConfigureAwait(false))
            {
                token.ThrowIfCancellationRequested();
                await onChange(change).ConfigureAwait(false);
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
            if (token.IsCancellationRequested && !Volatile.Read(ref _stopRequested))
                Volatile.Write(ref _state, (int)DiscoveryRunState.Completed);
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
