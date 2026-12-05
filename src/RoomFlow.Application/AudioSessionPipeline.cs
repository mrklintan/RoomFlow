using System.Collections.Immutable;
using RoomFlow.Core;

namespace RoomFlow.Application;

public interface ISessionPipelineLifetime
{
    Task Completion { get; }
}

public interface ISessionPipelineControls : IReceiverDelayController
{
    Task<int> SetVolumeAsync(ReceiverId receiver, VolumeState requested, CancellationToken cancellationToken);
}

// Each user Start gets fresh capture/engine/routing owners. Discovery has a separate lifetime.
public sealed class AudioSessionPipelineFactory(
    Func<IAirPlayEngine> engineFactory,
    Func<ISystemAudioCapture> captureFactory,
    Func<IAudioRouting> routingFactory,
    IReceiverCatalog? catalog = null) : ISessionPipelineFactory
{
    public ISessionPipeline Create() => new AudioSessionPipeline(engineFactory(), captureFactory(), routingFactory(), catalog);
}

public sealed class AudioSessionPipeline(IAirPlayEngine engine, ISystemAudioCapture capture, IAudioRouting routing, IReceiverCatalog? catalog = null)
    : ISessionPipeline, ISessionPipelineLifetime, ISessionPipelineControls, IActiveReceiverSessions, IReceiverStreamTelemetry
{
    public static AudioFormat StreamFormat { get; } = new(44100, AudioSampleType.Pcm16,
        AudioByteOrder.LittleEndian, [AudioChannel.Left, AudioChannel.Right]);
    private readonly CancellationTokenSource _streamStop = new();
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _firstFrame = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private RoutingLease? _lease;
    private ImmutableArray<ResolvedReceiver> _selection;
    private Task? _pump;
    private Task? _routingWatch;
    private int _prepared;
    private int _started;
    private int _stopping;
    private bool _routingOwned;
    private ImmutableHashSet<ReceiverId> _receivers = [];
    private readonly HashSet<object> _disposedOwners = new(ReferenceEqualityComparer.Instance);
    public ReceiverStreamTelemetry? GetTelemetry(ReceiverId receiver) => (engine as IReceiverStreamTelemetry)?.GetTelemetry(receiver);
    public bool RoutingOwned => _routingOwned;
    public ImmutableArray<ReceiverId> ActiveReceivers => engine is IActiveReceiverSessions sessions ? sessions.ActiveReceivers : _receivers.ToImmutableArray();
    public Task Completion => _completion.Task;

    public async Task PrepareAsync(SessionRequest request, CancellationToken cancellationToken)
    {
        var stage=PreparationStage.Catalog;
        try
        {
        if (Interlocked.Exchange(ref _prepared, 1) != 0) throw new InvalidOperationException("The session is single use.");
        if (!engine.Capabilities.Available)
            throw new RoomFlowException(ErrorCode.EngineUnavailable, engine.Capabilities.Status);
        if (catalog is not null) _selection = catalog.ResolveSelection(request.Receivers.Select(r => r.Id));
        _receivers = request.Receivers.Select(r => r.Id).ToImmutableHashSet();
        // Prepare reserves a journal/endpoint; Commit owns the actual default-device switch.
        // Authenticate every requested receiver before changing local playback routing.
        stage=PreparationStage.RoutingReservation;
        _lease = await routing.PrepareAsync(cancellationToken).ConfigureAwait(false);
        stage=PreparationStage.ReceiverPrepare;
        await engine.PrepareGroupAsync(request, StreamFormat, cancellationToken).ConfigureAwait(false);
        }
        catch(Exception error) when(error is not OperationCanceledException || !cancellationToken.IsCancellationRequested){throw PreparationFailures.Wrap(error,stage);}
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var stage=PreparationStage.CaptureReady;
        try
        {
        if (_lease is null || Interlocked.Exchange(ref _started, 1) != 0)
            throw new InvalidOperationException("Prepare the session before Start.");
        cancellationToken.ThrowIfCancellationRequested();
        if (catalog is not null) catalog.EnsureCurrentSelection(_selection, PreparationCheckpoint.BeforeCapture);
        // Mark potential ownership before Commit so partial routing failure is always restored.
        _routingOwned = true;
        if (routing is IAudioRoutingLifetime lifetime) _routingWatch = WatchRoutingAsync(lifetime);
        bool processLoopback = _lease.CaptureEndpointId == "roomflow:process-loopback";
        if (!processLoopback){stage=PreparationStage.RoutingCommit;await routing.CommitAsync(_lease,cancellationToken).ConfigureAwait(false);stage=PreparationStage.CaptureReady;}
        _pump = PumpAsync(_lease.CaptureEndpointId);
        // Native initialization can succeed while Windows is quiet. A real readiness
        // acknowledgement avoids mistaking a silent desktop for a capture timeout.
        Task ready = capture is ISystemAudioCaptureReadiness readiness ? readiness.Ready : _firstFrame.Task;
        Task first = await Task.WhenAny(ready, _completion.Task).WaitAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
        await first.ConfigureAwait(false);
        await ready.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
        if (processLoopback)
        {
            if (catalog is not null) catalog.EnsureCurrentSelection(_selection, PreparationCheckpoint.BeforeRoutingCommit);
            stage=PreparationStage.RoutingCommit;
            await routing.CommitAsync(_lease, cancellationToken).ConfigureAwait(false);
        }
        if (_completion.Task.IsCompleted) await _completion.Task.ConfigureAwait(false);
        }
        catch(Exception error) when(error is not OperationCanceledException || !cancellationToken.IsCancellationRequested){throw PreparationFailures.Wrap(error,stage);}
    }

    private async Task WatchRoutingAsync(IAudioRoutingLifetime lifetime)
    {
        try
        {
            await lifetime.Failure.WaitAsync(_streamStop.Token).ConfigureAwait(false);
            throw new RoomFlowException(ErrorCode.RoutingFailed, "The Windows audio routing monitor ended unexpectedly.");
        }
        catch (OperationCanceledException) when (_streamStop.IsCancellationRequested) { }
        catch (Exception error)
        {
            _completion.TrySetException(error);
            await _streamStop.CancelAsync().ConfigureAwait(false);
        }
    }

    private async Task PumpAsync(string endpoint)
    {
        try
        {
            long expectedSequence = 0, expectedPosition = 0;
            await foreach (var frame in capture.StartAsync(endpoint, StreamFormat, _streamStop.Token).ConfigureAwait(false))
            {
                if (frame.Format.SampleRate != StreamFormat.SampleRate || frame.Format.SampleType != StreamFormat.SampleType ||
                    frame.Format.ByteOrder != StreamFormat.ByteOrder || !frame.Format.ChannelOrder.SequenceEqual(StreamFormat.ChannelOrder) ||
                    frame.Sequence != expectedSequence || frame.SamplePosition != expectedPosition ||
                    frame.Data.IsDefaultOrEmpty || frame.Data.Length > 65536 || frame.Data.Length % 4 != 0)
                    throw new RoomFlowException(ErrorCode.CaptureFailed, "System audio capture lost its continuous stereo timeline.");
                await engine.SendAudioAsync(frame, _streamStop.Token).ConfigureAwait(false);
                expectedSequence++;
                expectedPosition = checked(expectedPosition + frame.Data.Length / 4);
                _firstFrame.TrySetResult();
            }
            if (!_streamStop.IsCancellationRequested)
                throw new RoomFlowException(ErrorCode.CaptureFailed, "System audio capture ended unexpectedly.");
            _completion.TrySetResult();
        }
        catch (OperationCanceledException) when (_streamStop.IsCancellationRequested)
        {
            _firstFrame.TrySetCanceled(_streamStop.Token);
            _completion.TrySetResult();
        }
        catch (Exception error)
        {
            _firstFrame.TrySetException(error);
            _completion.TrySetException(error);
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        // Coordinator owns serialization; cancellation of its caller never cancels cleanup.
        Interlocked.Exchange(ref _stopping, 1);
        var errors=new List<Exception>();
        async Task Attempt(Func<Task> cleanup){try{await cleanup().ConfigureAwait(false);}catch(Exception error){errors.Add(error);}}
        // A completed runtime task (even faulted) owns no live worker. Observe
        // its failure once through Completion; never replay it as an endlessly
        // retryable cleanup failure after the actual owners have stopped.
        async Task JoinRuntime(Task task){try{await task.ConfigureAwait(false);}catch(Exception error){_completion.TrySetException(error);}}
        await Attempt(()=>_streamStop.CancelAsync()).ConfigureAwait(false);
        if(_routingWatch is not null){await JoinRuntime(_routingWatch).ConfigureAwait(false);_routingWatch=null;}
        await Attempt(()=>capture.StopAsync(CancellationToken.None)).ConfigureAwait(false);
        await Attempt(()=>engine.StopAsync(CancellationToken.None)).ConfigureAwait(false);
        if(_pump is not null){await JoinRuntime(_pump).ConfigureAwait(false);_pump=null;}
        _completion.TrySetResult();
        if(errors.Count>0)throw new AggregateException("Session cleanup could not complete.",errors);
    }

    public async Task RestoreAsync(CancellationToken cancellationToken)
    {
        if (_lease is not null)
        {
            await routing.RestoreAsync(_lease, cancellationToken).ConfigureAwait(false);
            _routingOwned = false;
            _lease = null;
        }
        // Dispose each distinct single-use owner only after confirmed restoration.
        // A failed restore keeps owners/journal available for explicit cleanup retry.
        var disposalErrors=new List<Exception>();
        foreach (object owner in new object[] { capture, engine, routing }.Distinct(ReferenceEqualityComparer.Instance))
            if (!_disposedOwners.Contains(owner) && owner is IAsyncDisposable disposable)
            { try{await disposable.DisposeAsync().ConfigureAwait(false);_disposedOwners.Add(owner);}catch(Exception error){disposalErrors.Add(error);} }
        if(disposalErrors.Count>0)throw new AggregateException("Session owner disposal remains incomplete.",disposalErrors);
    }

    public Task<int> SetVolumeAsync(ReceiverId receiver, VolumeState requested, CancellationToken cancellationToken)
    {
        RequireActive(receiver);
        return engine.SetVolumeAsync(receiver, requested.RequestedEffective, cancellationToken);
    }

    public Task<DelayState> SetReceiverDelayAsync(ReceiverId receiver, ReceiverDelay requested, CancellationToken cancellationToken = default)
    {
        RequireActive(receiver);
        return engine.SetReceiverDelayAsync(receiver, requested, cancellationToken);
    }

    private void RequireActive(ReceiverId receiver)
    {
        if (_started == 0 || _stopping != 0 || !_receivers.Contains(receiver))
            throw new RoomFlowException(ErrorCode.SessionFailed, "The receiver has no active audio session.");
    }
}
