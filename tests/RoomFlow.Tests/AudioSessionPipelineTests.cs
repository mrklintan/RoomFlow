using System.Runtime.CompilerServices;
using System.Threading.Channels;
using RoomFlow.Application;
using RoomFlow.Core;

namespace RoomFlow.Tests;

public sealed class AudioSessionPipelineTests
{
    private static readonly ReceiverId Receiver = new("synthetic-receiver");
    private static SessionRequest Request() => new([new(Receiver, new VolumeState(20, 50))]);

    [Fact]
    public async Task AuthenticationFailureNeverCommitsLocalRoutingAndStillAttemptsBothCleanupOwners()
    {
        var engine = new Engine { PrepareError = new RoomFlowException(ErrorCode.PairingRequired, "Enter the receiver PIN.") };
        var capture = new Capture();
        var routing = new Routing();
        var coordinator = Coordinator(engine, capture, routing);
        Assert.Equal(SessionStartResult.Failed, await coordinator.StartAsync(Request()));
        Assert.Equal(0, routing.Commits);
        Assert.Equal(0, capture.Starts);
        Assert.Equal(1, engine.Stops);
        Assert.Equal(1, routing.Restores);
        Assert.False(coordinator.Snapshot.RoutingOwned);
        Assert.Equal(ErrorCode.PairingRequired, coordinator.Snapshot.Errors[0].Code);
    }

    [Fact]
    public async Task TransportFailureAfterStartAutomaticallyStopsCaptureAndRestoresRoutingWithoutReconnect()
    {
        var engine = new Engine();
        var capture = new Capture();
        var routing = new Routing();
        var coordinator = Coordinator(engine, capture, routing);
        capture.Frames.Writer.TryWrite(Frame(0));
        Assert.Equal(SessionStartResult.Started, await coordinator.StartAsync(Request()));
        engine.SendError = new RoomFlowException(ErrorCode.EngineExited, "The receiver disconnected.");
        capture.Frames.Writer.TryWrite(Frame(1));
        await UntilAsync(() => coordinator.Snapshot.Phase == SessionPhase.Faulted);
        Assert.Equal(1, engine.Prepares);
        Assert.Equal(1, engine.Stops);
        Assert.Equal(1, capture.Stops);
        Assert.Equal(1, routing.Restores);
        Assert.False(coordinator.Snapshot.RoutingOwned);
        Assert.Empty(coordinator.Snapshot.Active);
        Assert.Equal(ErrorCode.EngineExited, coordinator.Snapshot.Errors[0].Code);
    }

    [Fact]
    public async Task UserStopCancelsCaptureAndRestoresWithoutAnUnexpectedExitError()
    {
        var engine = new Engine();
        var capture = new Capture();
        var routing = new Routing();
        var coordinator = Coordinator(engine, capture, routing);
        capture.Frames.Writer.TryWrite(Frame(0));
        Assert.Equal(SessionStartResult.Started, await coordinator.StartAsync(Request()));
        await coordinator.StopAsync();
        Assert.Equal(SessionPhase.Ready, coordinator.Snapshot.Phase);
        Assert.Empty(coordinator.Snapshot.Errors);
        Assert.Equal(1, routing.Restores);
        Assert.False(coordinator.Snapshot.RoutingOwned);
    }

    [Fact]
    public async Task DiscontinuousCaptureCannotSilentlyContinueOnAnInventedTimeline()
    {
        var engine = new Engine();
        var capture = new Capture();
        var routing = new Routing();
        var coordinator = Coordinator(engine, capture, routing);
        capture.Frames.Writer.TryWrite(Frame(0));
        Assert.Equal(SessionStartResult.Started, await coordinator.StartAsync(Request()));
        capture.Frames.Writer.TryWrite(Frame(3));
        await UntilAsync(() => coordinator.Snapshot.Phase == SessionPhase.Faulted);
        Assert.Equal(1, engine.Sends);
        Assert.Equal(ErrorCode.CaptureFailed, coordinator.Snapshot.Errors[0].Code);
        Assert.Equal(1, routing.Restores);
    }

    [Fact]
    public async Task FailedWorkerCleanupRemainsPendingAfterCloseEvenWhenRoutingWasRestored()
    {
        var engine = new Engine();
        var capture = new Capture();
        var routing = new Routing();
        var coordinator = Coordinator(engine, capture, routing);
        capture.Frames.Writer.TryWrite(Frame(0));
        Assert.Equal(SessionStartResult.Started, await coordinator.StartAsync(Request()));
        engine.StopError = new InvalidOperationException("Synthetic worker cleanup failure.");
        await coordinator.CloseAsync();
        Assert.True(coordinator.Snapshot.IsClosed);
        Assert.True(coordinator.Snapshot.CleanupPending);
        Assert.False(coordinator.Snapshot.RoutingOwned);
        engine.StopError = null;
        await coordinator.StopAsync();
        Assert.False(coordinator.Snapshot.CleanupPending);
        Assert.Equal(SessionPhase.Closed, coordinator.Snapshot.Phase);
        Assert.Equal(1, routing.Restores);
    }

    [Fact]
    public async Task AReadyCaptureCanStartOnAQuietDesktopWithoutInventingAudioFrames()
    {
        var engine = new Engine();
        var capture = new ReadyCapture();
        var routing = new Routing();
        var coordinator = Coordinator(engine, capture, routing);
        Assert.Equal(SessionStartResult.Started, await coordinator.StartAsync(Request()));
        Assert.Equal(1, capture.Starts);
        Assert.Equal(0, engine.Sends);
        await coordinator.StopAsync();
        Assert.Equal(1, routing.Restores);
    }

    [Fact]
    public async Task IndependentlyAllocatedEquivalentStereoFormatIsAcceptedByValue()
    {
        var engine = new Engine();
        var capture = new Capture();
        var routing = new Routing();
        var coordinator = Coordinator(engine, capture, routing);
        var equivalent = new AudioFormat(44100, AudioSampleType.Pcm16, AudioByteOrder.LittleEndian, [AudioChannel.Left, AudioChannel.Right]);
        capture.Frames.Writer.TryWrite(new(0, 0, equivalent, new byte[4096]));
        Assert.Equal(SessionStartResult.Started, await coordinator.StartAsync(Request()));
        await coordinator.StopAsync();
    }

    [Fact]
    public async Task ProcessLoopbackIsActuallyStartedBeforeMuteCommitEvenOnAQuietDesktop()
    {
        var engine = new Engine(); var capture = new ReadyCapture();
        var routing = new Routing { CaptureEndpoint = "roomflow:process-loopback", BeforeCommit = () => Assert.Equal(1, capture.Starts) };
        var coordinator = Coordinator(engine, capture, routing);
        Assert.Equal(SessionStartResult.Started, await coordinator.StartAsync(Request()));
        Assert.Equal(0, engine.Sends);
        await coordinator.StopAsync();
        Assert.Equal(1, engine.Disposals); Assert.Equal(1, capture.Disposals); Assert.Equal(1, routing.Disposals);
    }

    [Fact]
    public async Task RoutingCoverageFailureStopsCaptureAndRestoresWithoutWaitingForAnotherAudioPacket()
    {
        var engine = new Engine(); var capture = new ReadyCapture(); var routing = new Routing();
        var coordinator = Coordinator(engine, capture, routing);
        Assert.Equal(SessionStartResult.Started, await coordinator.StartAsync(Request()));
        routing.FailCoverage();
        await UntilAsync(() => coordinator.Snapshot.Phase == SessionPhase.Faulted);
        Assert.Equal(1, capture.Stops); Assert.Equal(1, routing.Restores);
        Assert.Equal(ErrorCode.RoutingFailed, coordinator.Snapshot.Errors[0].Code);
    }

    [Fact]
    public async Task DisposeFailureAfterRestorationCanBeRetriedWithoutRestoringOrDisposingSuccessfulOwnersTwice()
    {
        var engine = new Engine(); var capture = new ReadyCapture(); var routing = new Routing { DisposeFails = true };
        var coordinator = Coordinator(engine, capture, routing);
        Assert.Equal(SessionStartResult.Started, await coordinator.StartAsync(Request()));
        await coordinator.StopAsync();
        Assert.True(coordinator.Snapshot.CleanupPending);
        routing.DisposeFails = false;
        await coordinator.StopAsync();
        Assert.False(coordinator.Snapshot.CleanupPending);
        Assert.Equal(1, routing.Restores); Assert.Equal(1, engine.Disposals); Assert.Equal(1, capture.Disposals); Assert.Equal(2, routing.Disposals);
    }

    [Theory][InlineData(false)][InlineData(true)]
    public async Task ActualPreparationRecheckRejectsChangedEndpointBeforeMuteButAllowsCosmeticRefresh(bool cosmetic)
    {
        var catalog=new ChangingCatalog();var engine=new Engine{AfterPrepare=()=>{catalog.Refresh=true;catalog.Cosmetic=cosmetic;}};
        var capture=new ReadyCapture();var routing=new Routing{CaptureEndpoint="roomflow:process-loopback"};
        var coordinator=new SessionCoordinator(new AudioSessionPipelineFactory(()=>engine,()=>capture,()=>routing,catalog));
        Assert.Equal(cosmetic?SessionStartResult.Started:SessionStartResult.Failed,await coordinator.StartAsync(Request()));
        if(!cosmetic){Assert.Equal(0,routing.Commits);Assert.Equal(0,capture.Starts);Assert.Equal(1,routing.Restores);Assert.Equal(1,engine.Stops);}
        await coordinator.CloseAsync();
    }
    [Fact]public async Task EndpointChangeDuringCaptureReadinessStillPreventsMuteAndCleansEveryOwner()
    {
        var catalog=new ChangingCatalog();var engine=new Engine();var capture=new MutationReadyCapture(()=>catalog.Refresh=true);var routing=new Routing{CaptureEndpoint="roomflow:process-loopback"};
        var coordinator=new SessionCoordinator(new AudioSessionPipelineFactory(()=>engine,()=>capture,()=>routing,catalog));
        Assert.Equal(SessionStartResult.Failed,await coordinator.StartAsync(Request()));Assert.Equal(0,routing.Commits);Assert.Equal(1,capture.Stops);Assert.Equal(1,engine.Stops);Assert.Equal(1,routing.Restores);Assert.False(coordinator.Snapshot.RoutingOwned);
    }
    private sealed class MutationReadyCapture(Action mutate):Capture,ISystemAudioCaptureReadiness{public Task Ready{get{mutate();return Task.CompletedTask;}}}
    private sealed class ChangingCatalog:IReceiverCatalog
    {
        public bool Refresh,Cosmetic;
        public ResolvedReceiver Resolve(ReceiverId id)=>new(new(Receiver,Refresh?"Renamed":"Original",[Receiver],false,GroupEvidence.Unknown){Grouping=ReceiverGrouping.Single},
            [new(Receiver,"Synthetic",[Refresh&&!Cosmetic?"192.0.2.2":"192.0.2.1"],System.Collections.Immutable.ImmutableDictionary<string,ushort>.Empty.Add("_airplay._tcp.local.",7000),ReceiverKind.Speaker,System.Collections.Immutable.ImmutableDictionary<string,string>.Empty,DateTimeOffset.UnixEpoch.AddSeconds(Refresh?20:1)){IdentityEvidence=ReceiverIdentityEvidence.AdvertisedDeviceId}]);
    }

    private static SessionCoordinator Coordinator(Engine engine, Capture capture, Routing routing) =>
        new(new AudioSessionPipelineFactory(() => engine, () => capture, () => routing));

    private static AudioFrame Frame(long sequence) => new(sequence, sequence * 1024,
        AudioSessionPipeline.StreamFormat, new byte[4096]);

    private static async Task UntilAsync(Func<bool> condition)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (!condition()) await Task.Delay(5, deadline.Token);
    }

    private sealed class Engine : IAirPlayEngine, IAsyncDisposable
    {
        public Exception? PrepareError;
        public Exception? SendError;
        public Exception? StopError;
        public int Prepares, Sends, Stops;
        public Action? AfterPrepare;
        public int Disposals;
        public ValueTask DisposeAsync() { Disposals++; return ValueTask.CompletedTask; }
        public EngineCapabilities Capabilities => new(true, true, true, true, "Synthetic test only");
        public Task PairAsync(ReceiverId receiver, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task PrepareGroupAsync(SessionRequest request, AudioFormat format, CancellationToken cancellationToken)
        {
            Prepares++; AfterPrepare?.Invoke();
            return PrepareError is null ? Task.CompletedTask : Task.FromException(PrepareError);
        }
        public Task SendAudioAsync(AudioFrame frame, CancellationToken cancellationToken)
        {
            if (SendError is not null) return Task.FromException(SendError);
            Sends++;
            return Task.CompletedTask;
        }
        public Task<int> SetVolumeAsync(ReceiverId receiver, int requestedEffective, CancellationToken cancellationToken) => Task.FromResult(requestedEffective);
        public Task StopAsync(CancellationToken cancellationToken) { Stops++; return StopError is null ? Task.CompletedTask : Task.FromException(StopError); }
        public Task<DelayState> SetReceiverDelayAsync(ReceiverId receiver, ReceiverDelay requested, CancellationToken cancellationToken = default) =>
            Task.FromResult(new DelayState(receiver, requested, null, DelayTransitionState.Pending));
    }

    private class Capture : ISystemAudioCapture, IAsyncDisposable
    {
        public readonly Channel<AudioFrame> Frames = Channel.CreateBounded<AudioFrame>(4);
        public int Starts, Stops;
        public int Disposals;
        public ValueTask DisposeAsync() { Disposals++; return ValueTask.CompletedTask; }
        public async IAsyncEnumerable<AudioFrame> StartAsync(string endpointId, AudioFormat format,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Starts++;
            await foreach (var frame in Frames.Reader.ReadAllAsync(cancellationToken)) yield return frame;
        }
        public Task StopAsync(CancellationToken cancellationToken) { Stops++; Frames.Writer.TryComplete(); return Task.CompletedTask; }
    }

    private sealed class ReadyCapture : Capture, ISystemAudioCaptureReadiness
    {
        public Task Ready => Task.CompletedTask;
    }

    private sealed class Routing : IAudioRouting, IAudioRoutingLifetime, IAsyncDisposable
    {
        public int Commits, Restores;
        public int Disposals;
        public bool DisposeFails;
        public string CaptureEndpoint { get; init; } = "synthetic-endpoint";
        public Action? BeforeCommit { get; init; }
        private readonly TaskCompletionSource _failure = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Failure => _failure.Task;
        public void FailCoverage() => _failure.TrySetException(new RoomFlowException(ErrorCode.RoutingFailed, "Synthetic endpoint inventory loss."));
        public ValueTask DisposeAsync() { Disposals++; return DisposeFails ? ValueTask.FromException(new IOException("Synthetic dispose failure.")) : ValueTask.CompletedTask; }
        public Task<RoutingLease> PrepareAsync(CancellationToken cancellationToken) => Task.FromResult(new RoutingLease(Guid.NewGuid(), CaptureEndpoint));
        public Task CommitAsync(RoutingLease lease, CancellationToken cancellationToken) { BeforeCommit?.Invoke(); Commits++; return Task.CompletedTask; }
        public Task RestoreAsync(RoutingLease lease, CancellationToken cancellationToken) { Restores++; return Task.CompletedTask; }
        public Task RecoverAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
