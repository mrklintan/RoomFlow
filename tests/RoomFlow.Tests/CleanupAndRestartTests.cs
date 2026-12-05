using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json;
using RoomFlow.AirPlay.Runtime;
using RoomFlow.Application;
using RoomFlow.Core;
namespace RoomFlow.Tests;

public sealed class CleanupAndRestartTests
{
    private static readonly ReceiverId Pair=new("PAIR"),Kitchen=new("KITCHEN"),A=new("device:020000000001"),B=new("device:020000000002");
    [Fact]
    public async Task ActualCleanupFrameSeparatesMissingReceiverAckFromReapedLocalOwnersAndNextPairPlusKitchenPrepare()
    {
        for(int attempt=0;attempt<2;attempt++)
        {
            var(app,native)=GuardianControlTests.MemoryPipe.Pair();var connection=new NativeHostConnection(app,app);int reaps=0;
            var host=new NativeAudioHost(new Catalog(),new NoCredentials(),connection,()=>{reaps++;native.Dispose();return Task.CompletedTask;});
            Task producer=Task.Run(async()=>
            {
                await HostFrame.WriteAsync(native,3,"{\"protocol\":1,\"pcmRate\":44100,\"channels\":2,\"bits\":16,\"codec\":\"mf-aac\",\"runtimeQualified\":false}"u8.ToArray(),default);
                using(var command=JsonDocument.Parse((await Read(native)).Bytes)){var groups=command.RootElement.GetProperty("command").GetProperty("groups");Assert.Equal(attempt==0?1:2,groups.GetArrayLength());Assert.Equal(2,groups[0].GetProperty("members").GetArrayLength());if(attempt==1)Assert.Equal(1,groups[1].GetProperty("members").GetArrayLength());}
                await Reply(native,1,true);
                _=await Read(native);
                if(attempt==0)await native.WriteAsync(Convert.FromHexString(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"fixtures","native-cleanup-37.hex"))));
                // Negative protocol result must still reap/close the original
                // owner, without confusing old stream failure with local liveness.
                await Reply(native,2,attempt==0);
            });
            var request=new SessionRequest(attempt==0?[new(Pair,new(100,25))]:[new(Pair,new(100,25)),new(Kitchen,new(100,25))]);
            await host.PrepareGroupAsync(request,AudioSessionPipeline.StreamFormat,default).WaitAsync(TimeSpan.FromSeconds(3));
            await host.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(3));await producer.WaitAsync(TimeSpan.FromSeconds(3));await host.DisposeAsync();Assert.Equal(1,reaps);
            var telemetry=host.GetTelemetry(Pair)!;Assert.True(telemetry.Cleanup!.ProcessReaped);Assert.Equal(attempt==0,telemetry.Cleanup.ProtocolStopAcknowledged);
            if(attempt==0){Assert.Equal(2,telemetry.Cleanup.TeardownAttempted);Assert.Equal(1,telemetry.Cleanup.TeardownAcknowledged);Assert.True(telemetry.Cleanup.ControlJoined);Assert.True(telemetry.Cleanup.ClockStopped);Assert.Equal(1,telemetry.Fault);
                var diagnostics=new SanitizedDiagnostics();diagnostics.Update(SessionSnapshot.Initial,[telemetry]);using var export=new MemoryStream();await diagnostics.ExportSanitizedAsync(export,default);using var doc=JsonDocument.Parse(export.ToArray());var cleanup=doc.RootElement.GetProperty("rooms")[0].GetProperty("cleanup");Assert.Equal(1,cleanup.GetProperty("teardownAcknowledged").GetInt32());Assert.True(cleanup.GetProperty("processReaped").GetBoolean());Assert.True(cleanup.GetProperty("clockStopped").GetBoolean());}
            else{Assert.Null(telemetry.Cleanup.TeardownAcknowledged);Assert.Null(telemetry.Cleanup.ClockStopped);}
        }
    }
    [Fact]
    public async Task CleanupCountsCannotExceedTheSelectedPhysicalMemberInventory()
    {
        var(app,native)=GuardianControlTests.MemoryPipe.Pair();var connection=new NativeHostConnection(app,app);connection.ExpectLogicalIds([1],new Dictionary<uint,int>{{1,1}});
        await HostFrame.WriteAsync(native,3,"{\"protocol\":1,\"pcmRate\":44100,\"channels\":2,\"bits\":16,\"codec\":\"mf-aac\",\"runtimeQualified\":false}"u8.ToArray(),default);
        await native.WriteAsync(Convert.FromHexString(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"fixtures","native-cleanup-37.hex"))));
        await Assert.ThrowsAsync<RoomFlowException>(()=>connection.Completion.WaitAsync(TimeSpan.FromSeconds(3)));native.Dispose();
    }
    [Fact]
    public async Task StopAfterCancellationCallbackAndDisposalErrorsStillAttemptsEveryOwnerAndCanFinish()
    {
        var engine=new Engine{DisposeFails=true};var capture=new Capture{BadCancellationCallback=true};var routing=new Routing();
        var coordinator=new SessionCoordinator(new Factory(new AudioSessionPipeline(engine,capture,routing)));
        Assert.Equal(SessionStartResult.Started,await coordinator.StartAsync(new([new(Pair,new(100,25))])));
        await capture.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));await coordinator.StopAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(1,engine.Stops);Assert.Equal(1,capture.Stops);Assert.Equal(1,routing.Restores);Assert.Equal(1,routing.Disposals);Assert.Equal(1,capture.Disposals);Assert.True(coordinator.Snapshot.CleanupPending);
        engine.DisposeFails=false;await coordinator.StopAsync().WaitAsync(TimeSpan.FromSeconds(3));Assert.False(coordinator.Snapshot.CleanupPending);Assert.Equal(SessionPhase.Ready,coordinator.Snapshot.Phase);Assert.Equal(1,routing.Restores);Assert.Equal(1,routing.Disposals);
    }
    [Theory][InlineData(false)][InlineData(true)]
    public async Task FreshFactoryAllowsPairStopThenPairAndKitchenWithoutReusingOldCaptureOrRuntimeCallback(bool failPrepare)
    {
        var firstEngine=new Engine{FailPrepare=failPrepare};var firstCapture=new Capture();var firstRouting=new Routing();var nextEngine=new Engine();var nextCapture=new Capture();var nextRouting=new Routing();
        var coordinator=new SessionCoordinator(new Factory(new AudioSessionPipeline(firstEngine,firstCapture,firstRouting),new AudioSessionPipeline(nextEngine,nextCapture,nextRouting)));
        Assert.Equal(failPrepare?SessionStartResult.Failed:SessionStartResult.Started,await coordinator.StartAsync(new([new(Pair,new(100,25))])));
        await coordinator.StopAsync().WaitAsync(TimeSpan.FromSeconds(3));Assert.Equal(SessionPhase.Ready,coordinator.Snapshot.Phase);Assert.False(coordinator.Snapshot.CleanupPending);Assert.Equal(1,firstEngine.Disposals);Assert.Equal(1,firstCapture.Disposals);
        Assert.Equal(SessionStartResult.Started,await coordinator.StartAsync(new([new(Pair,new(100,25)),new(Kitchen,new(100,25))])));
        Assert.Equal(2,nextEngine.Selected);Assert.Equal(SessionPhase.Streaming,coordinator.Snapshot.Phase);Assert.Equal(1,nextCapture.Starts);Assert.Equal(failPrepare?0:1,firstCapture.Starts);
        await coordinator.StopAsync().WaitAsync(TimeSpan.FromSeconds(3));Assert.Equal(SessionPhase.Ready,coordinator.Snapshot.Phase);Assert.False(coordinator.Snapshot.CleanupPending);Assert.Equal(1,nextEngine.Disposals);Assert.Equal(1,nextRouting.Restores);
    }
    [Fact]
    public async Task FaultedRoutingWatchWithThrowingCancellationCallbackCannotKeepClosedOwnersBlockingFreshStart()
    {
        var engine=new Engine();var capture=new Capture{BadCancellationCallback=true};var routing=new Routing();var nextEngine=new Engine();var nextCapture=new Capture();
        var coordinator=new SessionCoordinator(new Factory(new AudioSessionPipeline(engine,capture,routing),new AudioSessionPipeline(nextEngine,nextCapture,new Routing())));
        Assert.Equal(SessionStartResult.Started,await coordinator.StartAsync(new([new(Pair,new(100,25))])));await capture.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));routing.Fail();
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(3));while(coordinator.Snapshot.Phase!=SessionPhase.Faulted||coordinator.Snapshot.CleanupPending)await Task.Delay(5,deadline.Token);
        Assert.Equal(ErrorCode.RoutingFailed,Assert.Single(coordinator.Snapshot.Errors).Code);Assert.False(coordinator.Snapshot.RoutingOwned);Assert.Equal(1,engine.Stops);Assert.Equal(1,capture.Stops);Assert.Equal(1,routing.Restores);
        // The automatic first Stop already closed every owner. Start directly
        // from retained runtime Faulted state; no second cleanup Stop is needed.
        Assert.False(coordinator.Snapshot.CleanupPending);Assert.Equal(1,engine.Stops);
        Assert.Equal(SessionStartResult.Started,await coordinator.StartAsync(new([new(Pair,new(100,25)),new(Kitchen,new(100,25))])));Assert.Equal(2,nextEngine.Selected);Assert.Equal(SessionPhase.Streaming,coordinator.Snapshot.Phase);await coordinator.StopAsync().WaitAsync(TimeSpan.FromSeconds(3));Assert.Equal(SessionPhase.Ready,coordinator.Snapshot.Phase);
    }
    private static Task<(byte Kind,byte[] Bytes)> Read(Stream stream)=>HostFrame.ReadAsync(stream,default).WaitAsync(TimeSpan.FromSeconds(3));
    private static Task Reply(Stream stream,int id,bool ok)=>HostFrame.WriteAsync(stream,0,JsonSerializer.SerializeToUtf8Bytes(new{id,ok,error=ok?(string?)null:"engine-stop-failed"}),default);
    private sealed class Factory(params ISessionPipeline[] pipelines):ISessionPipelineFactory{private int next;public ISessionPipeline Create()=>pipelines[next++];}
    private sealed class Catalog:IReceiverCatalog
    {
        public ResolvedReceiver Resolve(ReceiverId id)=>new(new(id,"Synthetic",id==Pair?[A,B]:[Kitchen],false,GroupEvidence.ProtocolAdvertisement){Grouping=id==Pair?ReceiverGrouping.AdvertisedPair:ReceiverGrouping.Single},id==Pair?[Physical(A,1),Physical(B,2)]:[Physical(Kitchen,3)]);
        private static ReceiverDescriptor Physical(ReceiverId id,int number)=>new(id,"Synthetic",[$"192.0.2.{number}"],ImmutableDictionary<string,ushort>.Empty.Add("_airplay._tcp.local.",7000),ReceiverKind.Speaker,ImmutableDictionary<string,string>.Empty.Add("features","0x0,0x10300"),DateTimeOffset.UnixEpoch){IdentityEvidence=ReceiverIdentityEvidence.AdvertisedDeviceId};
    }
    private sealed class NoCredentials:ICredentialStore{public Task<byte[]?> LoadAsync(ReceiverId id,CancellationToken token)=>Task.FromResult<byte[]?>(null);public Task SaveAsync(ReceiverId id,ReadOnlyMemory<byte> data,CancellationToken token)=>throw new InvalidOperationException();public Task DeleteAsync(ReceiverId id,CancellationToken token)=>throw new InvalidOperationException();}
    private sealed class Engine:IAirPlayEngine,IAsyncDisposable
    {
        public bool FailPrepare,DisposeFails;public int Stops,Disposals,Selected;public EngineCapabilities Capabilities=>new(true,true,true,true,"Synthetic");
        public Task PrepareGroupAsync(SessionRequest request,AudioFormat format,CancellationToken token){Selected=request.Receivers.Length;return FailPrepare?Task.FromException(new IOException("Synthetic prepare failure")):Task.CompletedTask;}
        public Task PairAsync(ReceiverId id,CancellationToken token)=>Task.CompletedTask;public Task SendAudioAsync(AudioFrame frame,CancellationToken token)=>Task.CompletedTask;public Task StopAsync(CancellationToken token){Stops++;return Task.CompletedTask;}
        public Task<int> SetVolumeAsync(ReceiverId id,int volume,CancellationToken token)=>Task.FromResult(volume);public Task<DelayState> SetReceiverDelayAsync(ReceiverId id,ReceiverDelay delay,CancellationToken token=default)=>throw new InvalidOperationException();
        public ValueTask DisposeAsync(){Disposals++;return DisposeFails?ValueTask.FromException(new IOException("Synthetic disposal failure")):ValueTask.CompletedTask;}
    }
    private sealed class Capture:ISystemAudioCapture,ISystemAudioCaptureReadiness,IAsyncDisposable
    {
        public bool BadCancellationCallback;public int Starts,Stops,Disposals;public Task Ready=>Task.CompletedTask;public TaskCompletionSource Entered=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async IAsyncEnumerable<AudioFrame> StartAsync(string endpoint,AudioFormat format,[EnumeratorCancellation]CancellationToken token){Starts++;using var registration=token.Register(()=>{if(BadCancellationCallback)throw new IOException("Synthetic cancellation callback failure");});Entered.TrySetResult();await Task.Delay(Timeout.Infinite,token);yield break;}
        public Task StopAsync(CancellationToken token){Stops++;return Task.CompletedTask;}public ValueTask DisposeAsync(){Disposals++;return ValueTask.CompletedTask;}
    }
    private sealed class Routing:IAudioRouting,IAudioRoutingLifetime,IAsyncDisposable{private readonly TaskCompletionSource failure=new(TaskCreationOptions.RunContinuationsAsynchronously);public Task Failure=>failure.Task;public void Fail()=>failure.TrySetException(new RoomFlowException(ErrorCode.RoutingFailed,"Synthetic routing monitor fault"));public int Restores,Disposals;public Task<RoutingLease> PrepareAsync(CancellationToken token)=>Task.FromResult(new RoutingLease(Guid.NewGuid(),"synthetic"));public Task CommitAsync(RoutingLease lease,CancellationToken token)=>Task.CompletedTask;public Task RestoreAsync(RoutingLease lease,CancellationToken token){Restores++;return Task.CompletedTask;}public Task RecoverAsync(CancellationToken token)=>throw new InvalidOperationException();public ValueTask DisposeAsync(){Disposals++;return ValueTask.CompletedTask;}}
}
