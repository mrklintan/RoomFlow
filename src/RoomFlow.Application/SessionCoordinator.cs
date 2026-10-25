using System.Collections.Immutable;
using RoomFlow.Core;

namespace RoomFlow.Application;

/// <summary>
/// A start runs once; duplicate starts share its task. Stop/Close cancel preparation
/// immediately and wait for it before cleanup. No polling, retry, or reconnect exists.
/// Cancelling a Stop/Close caller cancels only its wait, never the required cleanup.
/// </summary>
public sealed class SessionCoordinator(ISessionPipelineFactory factory) : ISessionCoordinator
{
    private readonly object _sync = new();
    private SessionSnapshot _snapshot = SessionSnapshot.Initial;
    private CancellationTokenSource? _startCancellation;
    private Task<SessionStartResult>? _startTask;
    private Task? _stopTask;
    private ISessionPipeline? _pipeline;
    private bool _closed;

    public SessionSnapshot Snapshot { get { lock (_sync) return _snapshot; } }

    public Task<SessionStartResult> StartAsync(SessionRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            if (_stopTask is not null) throw new InvalidOperationException("Wait for Stop before starting again.");
            if (_startTask is { IsCompleted: false }) return _startTask.WaitAsync(cancellationToken);
            if (_snapshot.Phase == SessionPhase.Streaming) return Task.FromResult(SessionStartResult.AlreadyStreaming);
            if (_pipeline is not null) throw new InvalidOperationException("Cleanup failed. Retry Stop before starting again.");
            _startCancellation?.Dispose();
            _startCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _snapshot = new(SessionPhase.Preparing, request.Receivers.Select(r => r.Id).ToImmutableArray(),
                [], [], false, 0, false);
            _startTask = RunStartAsync(request, _startCancellation.Token);
            return _startTask;
        }
    }

    public Task StopAsync(CancellationToken cancellationToken = default) => RequestStop(false, cancellationToken);
    public Task CloseAsync(CancellationToken cancellationToken = default) => RequestStop(true, cancellationToken);

    // P01 establishes the live contract only. Do not emulate it by restarting a session.
    public Task<DelayState> SetReceiverDelayAsync(ReceiverId receiver, ReceiverDelay requested,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(receiver);
        ArgumentNullException.ThrowIfNull(requested);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromException<DelayState>(new RoomFlowException(ErrorCode.LiveDelayUnsupported,
            "Löpande delayjustering är inte implementerad."));
    }

    private Task RequestStop(bool close, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            _closed |= close;
            _snapshot = _snapshot with { IsClosed = _closed };
            if (_stopTask is null)
            {
                _snapshot = _snapshot with { Phase = SessionPhase.Stopping };
                var cancelledCallbacks = _startCancellation?.CancelAsync() ?? Task.CompletedTask;
                _stopTask = RunStopAsync(_startTask, cancelledCallbacks);
            }
            // Even a pre-cancelled caller must not suppress shutdown/cleanup.
            return _stopTask.WaitAsync(cancellationToken);
        }
    }

    private async Task<SessionStartResult> RunStartAsync(SessionRequest request, CancellationToken token)
    {
        await Task.Yield(); // Publish task ownership before an adapter can complete synchronously.
        ISessionPipeline? pipeline = null;
        SessionError? failure = null;
        bool cancelled = false;
        try
        {
            token.ThrowIfCancellationRequested();
            pipeline = factory.Create();
            lock (_sync) _pipeline = pipeline;
            await pipeline.PrepareAsync(request, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            await pipeline.StartAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            lock (_sync)
            {
                if (_snapshot.Phase == SessionPhase.Stopping) token.ThrowIfCancellationRequested();
                _snapshot = _snapshot with { Phase = SessionPhase.Streaming, Active = _snapshot.Selected,
                    RoutingOwned = pipeline.RoutingOwned };
            }
            return SessionStartResult.Started;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { cancelled = true; }
        catch (RoomFlowException ex) { failure = new(ex.Code, ex.Message); }
        catch (Exception) { failure = new(ErrorCode.SessionFailed, "Sessionen kunde inte startas. Försök starta igen."); }

        var cleanupErrors = pipeline is null ? ImmutableArray<SessionError>.Empty : await CleanupAsync(pipeline).ConfigureAwait(false);
        lock (_sync)
        {
            if (cleanupErrors.IsEmpty) _pipeline = null;
            var errors = failure is null ? cleanupErrors : cleanupErrors.Insert(0, failure);
            _snapshot = _snapshot with
            {
                Phase = _stopTask is not null ? SessionPhase.Stopping : errors.IsEmpty ? SessionPhase.Ready : SessionPhase.Faulted,
                Active = [], Errors = errors, RoutingOwned = pipeline?.RoutingOwned ?? false
            };
        }
        return cancelled && cleanupErrors.IsEmpty ? SessionStartResult.Cancelled : SessionStartResult.Failed;
    }

    private async Task RunStopAsync(Task<SessionStartResult>? start, Task cancelledCallbacks)
    {
        await Task.Yield();
        // Cancellation callback errors must not skip resource cleanup.
        try { await cancelledCallbacks.ConfigureAwait(false); } catch (Exception) { }
        if (start is not null) await start.ConfigureAwait(false);
        ISessionPipeline? pipeline;
        lock (_sync) pipeline = _pipeline;
        var errors = pipeline is null ? ImmutableArray<SessionError>.Empty : await CleanupAsync(pipeline).ConfigureAwait(false);
        lock (_sync)
        {
            if (errors.IsEmpty) _pipeline = null;
            _snapshot = _snapshot with
            {
                Phase = !errors.IsEmpty ? SessionPhase.Faulted : _closed ? SessionPhase.Closed : SessionPhase.Ready,
                Active = [], Errors = errors, RoutingOwned = pipeline?.RoutingOwned ?? false, IsClosed = _closed
            };
            _startCancellation?.Dispose();
            _startCancellation = null;
            _stopTask = null;
        }
    }

    private static async Task<ImmutableArray<SessionError>> CleanupAsync(ISessionPipeline pipeline)
    {
        var errors = ImmutableArray.CreateBuilder<SessionError>();
        try { await pipeline.StopAsync(CancellationToken.None).ConfigureAwait(false); }
        catch (Exception) { errors.Add(new(ErrorCode.SessionFailed, "Sessionen kunde inte stoppas helt. Försök stoppa igen.")); }
        // Always attempt restore, even if engine shutdown fails.
        try { await pipeline.RestoreAsync(CancellationToken.None).ConfigureAwait(false); }
        catch (Exception) { errors.Add(new(ErrorCode.RestoreFailed, "Ljudroutningen kunde inte återställas. Försök stoppa igen.")); }
        return errors.ToImmutable();
    }
}
