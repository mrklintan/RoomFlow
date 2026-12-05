using System.Text.Json;
using RoomFlow.Application;
using RoomFlow.AirPlay.Runtime;
using RoomFlow.Core;
namespace RoomFlow.Tests;

public sealed class RetainedPreparationFailureTests
{
    private static readonly ReceiverId A=new("synthetic-old"),B=new("synthetic-new");
    [Fact]
    public async Task FailedStartThenSuccessfulStopRetainsHistoricalDetailAndTelemetryButNewTargetClearsBoth()
    {
        var next=new TestSessionPipeline{HoldPrepare=true};
        var coordinator=new SessionCoordinator(new Factory(new InfoFailure(),next));
        Assert.Equal(SessionStartResult.Failed,await coordinator.StartAsync(new([new(A,new(100,25))])).WaitAsync(TimeSpan.FromSeconds(3)));
        var failure=coordinator.Snapshot.LastAttemptFailure;Assert.NotNull(failure);
        await coordinator.StopAsync().WaitAsync(TimeSpan.FromSeconds(3));
        await coordinator.StopAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(SessionPhase.Ready,coordinator.Snapshot.Phase);Assert.Empty(coordinator.Snapshot.Errors);
        Assert.False(coordinator.Snapshot.RoutingOwned);Assert.False(coordinator.Snapshot.CleanupPending);
        Assert.Equal(failure,coordinator.Snapshot.LastAttemptFailure);Assert.Equal(12,coordinator.GetTelemetry(A)!.InputFrames);
        var diagnostics=new SanitizedDiagnostics();
        diagnostics.Update(coordinator.Snapshot,[coordinator.GetTelemetry(A)!]);
        using(var export=new MemoryStream())
        {
            await diagnostics.ExportSanitizedAsync(export,default);using var json=JsonDocument.Parse(export.ToArray());
            Assert.Equal("Ready",json.RootElement.GetProperty("phase").GetString());
            Assert.False(json.RootElement.GetProperty("routingOwned").GetBoolean());
            var detail=json.RootElement.GetProperty("preparationFailure").GetProperty("details");
            Assert.Equal("ReceiverInfo",detail.GetProperty("stage").GetString());
            Assert.Equal("InfoExtendedValue",detail.GetProperty("audioRoute").GetString());
        }
        var start=coordinator.StartAsync(new([new(B,new(100,25))]));
        Assert.Null(coordinator.Snapshot.LastAttemptFailure);Assert.Null(coordinator.GetTelemetry(A));Assert.Null(coordinator.GetTelemetry(B));
        await next.EnteredPrepare.Task.WaitAsync(TimeSpan.FromSeconds(3));
        diagnostics.Update(coordinator.Snapshot,[]);
        using(var export=new MemoryStream()){await diagnostics.ExportSanitizedAsync(export,default);using var json=JsonDocument.Parse(export.ToArray());Assert.Equal(JsonValueKind.Null,json.RootElement.GetProperty("preparationFailure").ValueKind);Assert.Equal(0,json.RootElement.GetProperty("rooms").GetArrayLength());}
        next.ContinuePrepare.SetResult();Assert.Equal(SessionStartResult.Started,await start.WaitAsync(TimeSpan.FromSeconds(3)));
        await coordinator.StopAsync().WaitAsync(TimeSpan.FromSeconds(3));Assert.Equal(SessionPhase.Ready,coordinator.Snapshot.Phase);Assert.Null(coordinator.Snapshot.LastAttemptFailure);
    }

    [Fact]
    public async Task ActualNativeSchemaFrameRetainsPreciseCapabilityCategoryWithoutMisclassifyingPairing()
    {
        byte[] frame=Convert.FromHexString(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"fixtures","native-info-schema-34.hex")));
        var(app,native)=GuardianControlTests.MemoryPipe.Pair();var connection=new NativeHostConnection(app,app);
        connection.ExpectLogicalIds([1],new Dictionary<uint,int>{{1,1}});
        await HostFrame.WriteAsync(native,3,"{\"protocol\":1,\"pcmRate\":44100,\"channels\":2,\"bits\":16,\"codec\":\"mf-aac\",\"runtimeQualified\":false}"u8.ToArray(),default);
        Task call=connection.CallPrepareAsync(new{op="prepare"},default,TimeSpan.FromSeconds(2));_=await HostFrame.ReadAsync(native,default);
        await native.WriteAsync(frame);await HostFrame.WriteAsync(native,0,JsonSerializer.SerializeToUtf8Bytes(new{id=1,ok=false,error="engine-prepare-failed"}),default);
        var error=await Assert.ThrowsAsync<RoomFlowException>(()=>call);
        Assert.Equal(ErrorCode.SessionFailed,error.Code);Assert.Equal(PreparationStage.ReceiverInfo,error.Preparation!.Stage);
        Assert.Equal(PreparationFailureKind.ProtocolInvalid,error.Preparation.Outcome);Assert.Equal(ReceiverAudioRoute.InfoExtendedValue,error.Preparation.AudioRoute);
        Assert.Equal(200,error.Preparation.HttpStatus);Assert.Equal(HttpResponseProtocol.Rtsp10,error.Preparation.ResponseProtocol);
        Assert.Equal(HttpResponseFraming.ContentLength,error.Preparation.ResponseFraming);Assert.True(error.Preparation.ResponseCSeqPresent);native.Dispose();
    }

    private sealed class Factory(params ISessionPipeline[] pipelines):ISessionPipelineFactory{private int next;public ISessionPipeline Create()=>pipelines[next++];}
    private sealed class InfoFailure:ISessionPipeline,IReceiverStreamTelemetry
    {
        public bool RoutingOwned=>false;
        public Task PrepareAsync(SessionRequest request,CancellationToken token)=>throw new RoomFlowException(ErrorCode.SessionFailed,"Capability parsing failed."){Preparation=new(PreparationStage.ReceiverInfo,PreparationFailureKind.ProtocolInvalid,AudioRoute:ReceiverAudioRoute.InfoExtendedValue)};
        public Task StartAsync(CancellationToken token)=>throw new InvalidOperationException();
        public Task StopAsync(CancellationToken token)=>Task.CompletedTask;
        public Task RestoreAsync(CancellationToken token)=>Task.CompletedTask;
        public ReceiverStreamTelemetry? GetTelemetry(ReceiverId id)=>id==A?new(false,0,0,false,12,0,0,0,0,0,0):null;
    }
}
