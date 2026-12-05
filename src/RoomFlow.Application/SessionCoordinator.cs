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
    private SessionError? _runtimeFailure;
    private ImmutableDictionary<ReceiverId, ReceiverStreamTelemetry> _lastTelemetry = ImmutableDictionary<ReceiverId, ReceiverStreamTelemetry>.Empty;

    public SessionSnapshot Snapshot
    {
        get
        {
            lock (_sync) return _snapshot with
            {
                Active = _snapshot.Phase == SessionPhase.Streaming && _pipeline is IActiveReceiverSessions sessions ? sessions.ActiveReceivers : _snapshot.Active,
                CleanupPending = _pipeline is not null && _snapshot.Phase is SessionPhase.Faulted or SessionPhase.Closed or SessionPhase.Stopping
            };
        }
    }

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
            _lastTelemetry = _lastTelemetry.Clear();
            _startCancellation?.Dispose();
            _startCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _snapshot = new(SessionPhase.Preparing, request.Receivers.Select(r => r.Id).ToImmutableArray(),
                [], [], false, 0, false);
            _startTask = RunStartAsync(request, _startCancellation.Token);
            return _startTask;
        }
    }

    public ReceiverStreamTelemetry? GetTelemetry(ReceiverId receiver)
    {
        lock (_sync) return _snapshot.Phase == SessionPhase.Streaming
            ? (_pipeline as IReceiverStreamTelemetry)?.GetTelemetry(receiver) ?? _lastTelemetry.GetValueOrDefault(receiver)
            : _lastTelemetry.GetValueOrDefault(receiver);
    }
    private void CaptureTelemetry(ISessionPipeline? pipeline)
    {
        if (pipeline is not IReceiverStreamTelemetry telemetry) return;
        foreach (var receiver in _snapshot.Selected)
            if (telemetry.GetTelemetry(receiver) is {} state) _lastTelemetry = _lastTelemetry.SetItem(receiver,state with { Active = false });
    }

    public Task StopAsync(CancellationToken cancellationToken = default) => RequestStop(false, cancellationToken);
    public Task CloseAsync(CancellationToken cancellationToken = default) => RequestStop(true, cancellationToken);

    public Task<DelayState> SetReceiverDelayAsync(ReceiverId receiver, ReceiverDelay requested,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(receiver);
        ArgumentNullException.ThrowIfNull(requested);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
        {
            if (_snapshot.Phase != SessionPhase.Streaming || _pipeline is not ISessionPipelineControls controls)
                return Task.FromException<DelayState>(new RoomFlowException(ErrorCode.LiveDelayUnsupported,
                    "Live delay adjustment requires an active capable audio session."));
            return controls.SetReceiverDelayAsync(receiver, requested, cancellationToken);
        }
    }

    public Task<int> SetReceiverVolumeAsync(ReceiverId receiver, VolumeState requested,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(receiver);
        ArgumentNullException.ThrowIfNull(requested);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
        {
            if (_snapshot.Phase != SessionPhase.Streaming || _pipeline is not ISessionPipelineControls controls)
                return Task.FromException<int>(new RoomFlowException(ErrorCode.SessionFailed,
                    "Volume adjustment requires an active audio session."));
            return controls.SetVolumeAsync(receiver, requested, cancellationToken);
        }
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
        var preparationStage=PreparationStage.Factory;
        try
        {
            token.ThrowIfCancellationRequested();
            pipeline = factory.Create(request);
            lock (_sync) _pipeline = pipeline;
            preparationStage=PreparationStage.ReceiverPrepare;
            await pipeline.PrepareAsync(request, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            preparationStage=PreparationStage.CaptureReady;
            await pipeline.StartAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            lock (_sync)
            {
                if (_snapshot.Phase == SessionPhase.Stopping) token.ThrowIfCancellationRequested();
                _snapshot = _snapshot with { Phase = SessionPhase.Streaming, Active = _snapshot.Selected,
                    RoutingOwned = pipeline.RoutingOwned };
            }
            if (pipeline is ISessionPipelineLifetime lifetime) _ = ObserveLifetimeAsync(pipeline, lifetime.Completion);
            return SessionStartResult.Started;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { cancelled = true; }
        catch (RoomFlowException ex) { var detail=PreparationFailures.Wrap(ex,preparationStage); failure = new(detail.Code, detail.Message, detail.PreparationCheckpoint, detail.TargetChange, detail.Preparation); }
        catch (Exception error) { var detail=PreparationFailures.Wrap(error, preparationStage); failure = new(detail.Code, detail.Message, detail.PreparationCheckpoint, detail.TargetChange, detail.Preparation); }

        var cleanupErrors = pipeline is null ? ImmutableArray<SessionError>.Empty : await CleanupAsync(pipeline).ConfigureAwait(false);
        lock (_sync)
        {
            CaptureTelemetry(pipeline);
            if (cleanupErrors.IsEmpty) _pipeline = null;
            var errors = failure is null ? cleanupErrors : cleanupErrors.Insert(0, failure);
            _snapshot = _snapshot with
            {
                Phase = _stopTask is not null ? SessionPhase.Stopping : errors.IsEmpty ? SessionPhase.Ready : SessionPhase.Faulted,
                Active = [], Errors = errors, RoutingOwned = pipeline?.RoutingOwned ?? false,
                LastAttemptFailure = failure ?? _snapshot.LastAttemptFailure
            };
        }
        return cancelled && cleanupErrors.IsEmpty ? SessionStartResult.Cancelled : SessionStartResult.Failed;
    }

    private async Task ObserveLifetimeAsync(ISessionPipeline pipeline, Task completion)
    {
        SessionError failure;
        try
        {
            await completion.ConfigureAwait(false);
            failure = new(ErrorCode.EngineExited, "The audio session ended unexpectedly.");
        }
        catch (RoomFlowException error) { failure = new(error.Code, error.Message); }
        catch (Exception) { failure = new(ErrorCode.EngineExited, "The audio engine stopped. Start again when the receiver is available."); }
        Task stopping;
        lock (_sync)
        {
            // A stale callback from an old generation cannot stop a newer session.
            if (!ReferenceEquals(_pipeline, pipeline) || _stopTask is not null || _snapshot.Phase != SessionPhase.Streaming) return;
            _runtimeFailure = failure;
            stopping = RequestStop(false, CancellationToken.None);
        }
        await stopping.ConfigureAwait(false);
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
            CaptureTelemetry(pipeline);
            if (errors.IsEmpty) _pipeline = null;
            if (_runtimeFailure is not null)
            {
                errors = errors.Insert(0, _runtimeFailure);
                _runtimeFailure = null;
            }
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
        catch (Exception) { errors.Add(new(ErrorCode.SessionFailed, "The session could not stop completely. Try stopping again.")); }
        // Always attempt restore, even if engine shutdown fails.
        try { await pipeline.RestoreAsync(CancellationToken.None).ConfigureAwait(false); }
        catch (Exception) { errors.Add(new(ErrorCode.RestoreFailed, "Audio routing could not be restored. Try stopping again.")); }
        return errors.ToImmutable();
    }
}
