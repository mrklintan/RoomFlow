using System.Threading.Channels;
using RoomFlow.Core;

namespace RoomFlow.WindowsAudio;

// Run in the session-owned helper, never in the UI process. A completed lifetime
// means death/disconnection, not permission to reopen a process by its numeric PID.
public interface IGuardianLifetime
{
    Task Ended { get; }
}

public sealed class RoutingGuardian : IAudioRouting
{
    private readonly IAudioRouting _routing;
    private readonly IGuardianLifetime[] _lifetimes;
    private readonly Channel<Request> _requests = Channel.CreateBounded<Request>(new BoundedChannelOptions(8)
    {
        SingleReader = true, SingleWriter = false, FullMode = BoundedChannelFullMode.Wait,
        AllowSynchronousContinuations = false
    });
    private readonly CancellationTokenSource _ownerEnded = new();
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _run;
    private bool _routingFailed;
    private RoutingLease? _owned;
    public RoutingGuardian(IAudioRouting routing, params IGuardianLifetime[] lifetimes)
    {
        if (lifetimes.Length != 3) throw new ArgumentException("Supply retained UI, retained engine and authenticated control-channel lifetimes.", nameof(lifetimes));
        ArgumentNullException.ThrowIfNull(routing);
        if (lifetimes.Any(l => l is null)) throw new ArgumentException("A guardian lifetime is missing.", nameof(lifetimes));
        _routing = routing;
        _lifetimes = lifetimes.ToArray();
    }

    // This is the helper's main loop. The helper must stay alive until this task
    // completes; callers may not interpret IPC disconnection as successful restore.
    public async Task RunAsync(CancellationToken helperShutdown)
    {
        if (Interlocked.Exchange(ref _run, 1) != 0) throw new InvalidOperationException("The routing guardian is single use.");
        using var lifetimeStop = new CancellationTokenSource();
        Task watch = WatchAsync(helperShutdown, lifetimeStop.Token);
        _started.TrySetResult();
        Exception? failure = null;
        try
        {
            while (await _requests.Reader.WaitToReadAsync(_ownerEnded.Token).ConfigureAwait(false))
            {
                while (_requests.Reader.TryRead(out var request))
                {
                    if (_ownerEnded.IsCancellationRequested) { request.Fail(Stopped()); break; }
                    try
                    {
                        request.Cancellation.ThrowIfCancellationRequested();
                        using var operation = CancellationTokenSource.CreateLinkedTokenSource(request.Cancellation, _ownerEnded.Token);
                        switch (request.Kind)
                        {
                            case Command.Prepare:
                                if (_owned is not null) throw new InvalidOperationException("The guardian already owns routing.");
                                // Preserve the lease even if the UI dies before receiving it.
                                _owned = await _routing.PrepareAsync(operation.Token).ConfigureAwait(false);
                                request.Succeed(_owned);
                                break;
                            case Command.Commit:
                                RequireLease(request.Lease);
                                await _routing.CommitAsync(_owned!, operation.Token).ConfigureAwait(false);
                                request.Succeed(null);
                                break;
                            case Command.Restore:
                                RequireLease(request.Lease);
                                await RestoreOwnedAsync().ConfigureAwait(false);
                                request.Succeed(null);
                                break;
                            case Command.Recover:
                                if (_owned is not null) throw new InvalidOperationException("Stop this session before recovery.");
                                await _routing.RecoverAsync(operation.Token).ConfigureAwait(false);
                                request.Succeed(null);
                                break;
                        }
                    }
                    catch (Exception error) { request.Fail(error); }
                }
            }
        }
        catch (OperationCanceledException) when (_ownerEnded.IsCancellationRequested) { }
        finally
        {
            // Stop accepts no new commands. Finish any partially committed operation
            // before conditional rollback; cancellation must not suppress rollback.
            _requests.Writer.TryComplete();
            while (_requests.Reader.TryRead(out var request)) request.Fail(Stopped());
            try { await RestoreOwnedAsync().ConfigureAwait(false); }
            catch (Exception error) { failure = error; }
            await lifetimeStop.CancelAsync().ConfigureAwait(false);
            await watch.ConfigureAwait(false);
        }
        if (failure is not null) throw new RoomFlowException(ErrorCode.RestoreFailed,
            "The audio guardian could not restore Windows audio. The saved routing transaction was retained.");
        if (_routingFailed) throw new RoomFlowException(ErrorCode.RoutingFailed, "Windows audio coverage or ownership changed. Playback stopped and audio restoration was attempted.");
    }

    private async Task WatchAsync(CancellationToken helperShutdown, CancellationToken stopWatching)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(helperShutdown, stopWatching);
        Task cancelled = Task.Delay(Timeout.InfiniteTimeSpan, linked.Token);
        Task? routingFailure = (_routing as IAudioRoutingLifetime)?.Failure;
        var watches = _lifetimes.Select(l => l.Ended).Append(cancelled);
        if (routingFailure is not null) watches = watches.Append(routingFailure);
        Task ended = await Task.WhenAny(watches).ConfigureAwait(false);
        if (ended == routingFailure)
        {
            _routingFailed = true;
            try { await ended.ConfigureAwait(false); } catch (Exception) { /* Observed; expose only the bounded routing error above. */ }
        }
        // A failed lifetime observer is unsafe too. Never swallow it and keep audio running.
        if (!stopWatching.IsCancellationRequested) await _ownerEnded.CancelAsync().ConfigureAwait(false);
    }

    private async Task RestoreOwnedAsync()
    {
        if (_owned is null) return;
        await _routing.RestoreAsync(_owned, CancellationToken.None).ConfigureAwait(false);
        _owned = null;
    }

    private void RequireLease(RoutingLease? lease)
    {
        if (_owned is null || lease != _owned) throw new RoomFlowException(ErrorCode.RestoreFailed, "The routing transaction is not owned by this session.");
    }

    public async Task<RoutingLease> PrepareAsync(CancellationToken cancellationToken) =>
        (await SubmitAsync(Command.Prepare, null, cancellationToken).ConfigureAwait(false))!;
    public async Task CommitAsync(RoutingLease lease, CancellationToken cancellationToken) =>
        _ = await SubmitAsync(Command.Commit, lease, cancellationToken).ConfigureAwait(false);
    public async Task RestoreAsync(RoutingLease lease, CancellationToken cancellationToken) =>
        _ = await SubmitAsync(Command.Restore, lease, cancellationToken).ConfigureAwait(false);
    public async Task RecoverAsync(CancellationToken cancellationToken) =>
        _ = await SubmitAsync(Command.Recover, null, cancellationToken).ConfigureAwait(false);

    private async Task<RoutingLease?> SubmitAsync(Command kind, RoutingLease? lease, CancellationToken cancellationToken)
    {
        await _started.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        if (_ownerEnded.IsCancellationRequested) throw Stopped();
        var request = new Request(kind, lease, cancellationToken);
        try { await _requests.Writer.WriteAsync(request, cancellationToken).ConfigureAwait(false); }
        catch (ChannelClosedException) { throw Stopped(); }
        // Once accepted, retain the operation result/lease rather than abandoning
        // ownership when the caller's cancellation wins a race with preparation.
        return await request.Result.Task.ConfigureAwait(false);
    }

    private static RoomFlowException Stopped() => new(ErrorCode.RestoreFailed, "The audio guardian has stopped. No new routing changes are accepted.");
    private enum Command { Prepare, Commit, Restore, Recover }
    private sealed record Request(Command Kind, RoutingLease? Lease, CancellationToken Cancellation)
    {
        public TaskCompletionSource<RoutingLease?> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Succeed(RoutingLease? lease) => Result.TrySetResult(lease);
        public void Fail(Exception error) => Result.TrySetException(error);
    }
}
