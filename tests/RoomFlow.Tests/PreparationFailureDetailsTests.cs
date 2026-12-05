using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using RoomFlow.AirPlay.Runtime;
using RoomFlow.Application;
using RoomFlow.Core;
namespace RoomFlow.Tests;
public sealed class PreparationFailureDetailsTests
{
 private static readonly ReceiverId Id=new("synthetic-private-device");
 private static SessionRequest Request()=>new([new(Id,new(100,25))]);
 [Theory][InlineData("denied")][InlineData("closed")][InlineData("timeout")]
 public async Task ActualNativeProgressSurvivesFailureBeforeAnyRoomThroughRealReaderHostPipelineAndExport(string end)
 {
  byte[] fixture=Convert.FromHexString(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"fixtures","native-preparation-30.hex")));
  int first=5+System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(fixture.AsSpan(1));
  var(app,native)=GuardianControlTests.MemoryPipe.Pair();var connection=new NativeHostConnection(app,app);var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
  var store=new Store();var host=new NativeAudioHost(new Catalog(),store,connection,()=>{native.Dispose();done.TrySetResult();return Task.CompletedTask;},TimeSpan.FromMilliseconds(500));
  var routing=new Routing();var coordinator=new SessionCoordinator(new Factory(new AudioSessionPipeline(host,host,routing)));
  Task producer=Task.Run(async()=>{await Hello(native);using(var request=JsonDocument.Parse((await HostFrame.ReadAsync(native,default)).Bytes)){Assert.Equal("prepare",request.RootElement.GetProperty("command").GetProperty("op").GetString());Assert.Equal("persistent",request.RootElement.GetProperty("command").GetProperty("groups")[0].GetProperty("members")[0].GetProperty("authentication").GetProperty("mode").GetString());}
   await native.WriteAsync(end=="denied"?fixture:fixture.AsMemory(0,first));await native.FlushAsync();
   if(end=="denied")await HostFrame.WriteAsync(native,0,JsonSerializer.SerializeToUtf8Bytes(new{id=1,ok=false,error="engine-prepare-failed"}),default);
   else if(end=="closed")native.Dispose();
   await done.Task.WaitAsync(TimeSpan.FromSeconds(3));});
  Assert.Equal(SessionStartResult.Failed,await coordinator.StartAsync(Request()).WaitAsync(TimeSpan.FromSeconds(4)));await producer;
  var error=Assert.Single(coordinator.Snapshot.Errors);var details=error.Preparation!;Assert.NotNull(details);Assert.Equal(PreparationStage.ReceiverInfo,details.Stage);Assert.Equal(end switch{"denied"=>PreparationFailureKind.Denied,"closed"=>PreparationFailureKind.PeerClosed,_=>PreparationFailureKind.Timeout},details.Outcome);Assert.Equal(end=="denied"?403:null,details.HttpStatus);Assert.Equal(1,details.StoredAuthorizationMembers);Assert.Equal(0,details.SessionAuthorizationMembers);Assert.False(routing.Committed);Assert.True(routing.Restored);Assert.Null(coordinator.GetTelemetry(Id));Assert.Empty(coordinator.Snapshot.Active);Assert.False(coordinator.Snapshot.CleanupPending);Assert.Equal(0,store.Writes);
  using var output=await Export(coordinator);using var json=JsonDocument.Parse(output.ToArray());Assert.Empty(json.RootElement.GetProperty("rooms").EnumerateArray());var item=json.RootElement.GetProperty("preparationFailure").GetProperty("details");Assert.Equal("ReceiverInfo",item.GetProperty("stage").GetString());Assert.Equal(details.Outcome.ToString(),item.GetProperty("outcome").GetString());Assert.Equal(1,item.GetProperty("storedAuthorizationMembers").GetInt32());Assert.DoesNotContain("synthetic-private",Encoding.UTF8.GetString(output.ToArray()));Assert.DoesNotContain("192.0.2.",Encoding.UTF8.GetString(output.ToArray()));await coordinator.CloseAsync();
 }
 [Fact]public async Task ActualControlReaderFailureFieldsSurviveNativeClassifierSerializerAndManagedPreparationExport()
 {
  byte[] fixture=Convert.FromHexString(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"fixtures","native-control-framing-30.hex")));
  var(app,native)=GuardianControlTests.MemoryPipe.Pair();var connection=new NativeHostConnection(app,app);var host=new NativeAudioHost(new Catalog(),new Store(),connection,()=>{native.Dispose();return Task.CompletedTask;});var routing=new Routing();var coordinator=new SessionCoordinator(new Factory(new AudioSessionPipeline(host,host,routing)));
  Task producer=Task.Run(async()=>{await Hello(native);_=await HostFrame.ReadAsync(native,default);await native.WriteAsync(fixture);await native.FlushAsync();await HostFrame.WriteAsync(native,0,JsonSerializer.SerializeToUtf8Bytes(new{id=1,ok=false,error="engine-prepare-failed"}),default);});
  Assert.Equal(SessionStartResult.Failed,await coordinator.StartAsync(Request()).WaitAsync(TimeSpan.FromSeconds(3)));await producer;var details=Assert.Single(coordinator.Snapshot.Errors).Preparation!;Assert.Equal(PreparationStage.PeerSetup,details.Stage);Assert.Equal(PreparationFailureKind.InvalidFraming,details.Outcome);Assert.Equal(200,details.HttpStatus);Assert.Equal(PairSetupFramingIssue.InvalidLength,details.FramingIssue);Assert.Equal(HttpResponseProtocol.Rtsp10,details.ResponseProtocol);Assert.True(details.ResponseCSeqPresent);Assert.False(routing.Committed);Assert.True(routing.Restored);
  using var output=await Export(coordinator);using var json=JsonDocument.Parse(output.ToArray());var item=json.RootElement.GetProperty("preparationFailure").GetProperty("details");Assert.Equal("Rtsp10",item.GetProperty("responseProtocol").GetString());Assert.Equal("InvalidLength",item.GetProperty("framingIssue").GetString());Assert.True(item.GetProperty("responseCSeqPresent").GetBoolean());Assert.Empty(json.RootElement.GetProperty("rooms").EnumerateArray());Assert.DoesNotContain("PRIVATEDEVICE",Encoding.UTF8.GetString(output.ToArray()));await coordinator.CloseAsync();
 }
 [Theory][InlineData(false)][InlineData(true)]
 public async Task ActualCredentialLoadFailureKeepsInnerCauseAndStageWithoutAnyPrepareRequest(bool controller)
 {
  var(app,native)=GuardianControlTests.MemoryPipe.Pair();var connection=new NativeHostConnection(app,app);var store=new Store{FailController=controller,FailPeer=!controller};
  var host=new NativeAudioHost(new Catalog(),store,connection,()=>{native.Dispose();return Task.CompletedTask;});var routing=new Routing();var coordinator=new SessionCoordinator(new Factory(new AudioSessionPipeline(host,host,routing)));
  Task server=Task.Run(async()=>{await Hello(native);using var request=JsonDocument.Parse((await HostFrame.ReadAsync(native,default)).Bytes);Assert.Equal("stop",request.RootElement.GetProperty("command").GetProperty("op").GetString());await Ack(native,1);});
  Assert.Equal(SessionStartResult.Failed,await coordinator.StartAsync(Request()).WaitAsync(TimeSpan.FromSeconds(3)));await server;var details=Assert.Single(coordinator.Snapshot.Errors).Preparation!;Assert.Equal(controller?PreparationStage.ControllerCredentials:PreparationStage.ReceiverCredentials,details.Stage);Assert.Contains(details.Causes,cause=>cause.Kind==PreparationCauseKind.Aggregate);Assert.Contains(details.Causes,cause=>cause.Kind==PreparationCauseKind.Com&&cause.Code==PreparationErrorCode.ClassNotRegistered);Assert.True(routing.Restored);Assert.False(routing.Committed);
  using var output=await Export(coordinator);string text=Encoding.UTF8.GetString(output.ToArray());Assert.DoesNotContain("PRIVATE",text);Assert.DoesNotContain("9988",text);Assert.Contains("ClassNotRegistered",text);Assert.Equal(0,store.Writes);await coordinator.CloseAsync();
 }
 [Theory][InlineData(false)][InlineData(true)]
 public async Task FactoryOrRoutingReservationFailureIsRetainedBeforeRoomsAndCleanupDoesNotReplaceIt(bool routingFailure)
 {
  var routing=new Routing{FailPrepare=routingFailure};ISessionPipelineFactory factory=routingFailure?new Factory(new AudioSessionPipeline(new Engine(),new Capture(),routing)):new ThrowingFactory();var coordinator=new SessionCoordinator(factory);
  Assert.Equal(SessionStartResult.Failed,await coordinator.StartAsync(Request()));var detail=coordinator.Snapshot.Errors[0].Preparation!;Assert.Equal(routingFailure?PreparationStage.RoutingReservation:PreparationStage.Factory,detail.Stage);Assert.Contains(detail.Causes,cause=>cause.Kind==PreparationCauseKind.Com);using var output=await Export(coordinator);Assert.DoesNotContain("PRIVATE",Encoding.UTF8.GetString(output.ToArray()));await coordinator.CloseAsync();
 }
 [Fact]public async Task CaptureReadinessFailureIsRetainedAndRestoredBeforeAnyRoutingCommit()
 {
  var routing=new Routing();var coordinator=new SessionCoordinator(new Factory(new AudioSessionPipeline(new Engine(),new FailedReadiness(),routing)));
  Assert.Equal(SessionStartResult.Failed,await coordinator.StartAsync(Request()).WaitAsync(TimeSpan.FromSeconds(3)));var detail=coordinator.Snapshot.Errors[0].Preparation!;Assert.Equal(PreparationStage.CaptureReady,detail.Stage);Assert.Contains(detail.Causes,cause=>cause.Kind==PreparationCauseKind.Com);Assert.True(routing.Restored);Assert.False(routing.Committed);Assert.False(coordinator.Snapshot.RoutingOwned);await coordinator.CloseAsync();
 }
 [Fact]public void ExceptionChainAndExportHaveClosedCodesAndDepthBounds()
 {
  Exception error=new COMException("PRIVATE PIN9988",unchecked((int)0x87654321));for(int i=0;i<12;i++)error=new InvalidOperationException("PRIVATE",error);var wrapped=PreparationFailures.Wrap(error,PreparationStage.Factory);Assert.Same(error,wrapped.InnerException);Assert.Equal(8,wrapped.Preparation!.Causes.Length);Assert.All(wrapped.Preparation.Causes,cause=>Assert.True(Enum.IsDefined(cause.Code)));
 }
 [Theory][InlineData("id")][InlineData("sequence")][InlineData("stage")][InlineData("logical")][InlineData("outcome")][InlineData("replay")][InlineData("response_protocol")][InlineData("response_framing")][InlineData("audio_route")]
 public async Task PreparationWireRejectsUnrequestedOutOfRangeOrReplayedState(string field)
 {
  var(app,native)=GuardianControlTests.MemoryPipe.Pair();var connection=new NativeHostConnection(app,app);connection.ExpectLogicalIds([1],new Dictionary<uint,int>{{1,1}});await Hello(native);Task call=connection.CallPrepareAsync(new{op="prepare"},default,TimeSpan.FromSeconds(2));_=await HostFrame.ReadAsync(native,default);
  var value=new Dictionary<string,object?>{{"id",1},{"sequence",0},{"stage",17},{"logical",1},{"member",1},{"outcome",0},{"http_status",null},{"tlv_error",null},{"framing_issue",0},{"response_protocol",0},{"response_framing",0},{"cseq_present",false},{"audio_route",0}};if(field=="replay")await HostFrame.WriteAsync(native,10,JsonSerializer.SerializeToUtf8Bytes(value),default);else value[field]=field switch{"id"=>2,"sequence"=>1,"stage"=>99,"logical"=>2,_=>99};await HostFrame.WriteAsync(native,10,JsonSerializer.SerializeToUtf8Bytes(value),default);var error=await Assert.ThrowsAsync<RoomFlowException>(()=>call.WaitAsync(TimeSpan.FromSeconds(3)));Assert.Equal(field=="replay"?PreparationStage.ReceiverInfo:PreparationStage.ReceiverPrepare,error.Preparation?.Stage);native.Dispose();
 }
 private static async Task<MemoryStream> Export(SessionCoordinator coordinator){var diagnostics=new SanitizedDiagnostics();diagnostics.Update(coordinator.Snapshot,[]);var output=new MemoryStream();await diagnostics.ExportSanitizedAsync(output,default);return output;}
 private static Exception Fault()=>new AggregateException("PRIVATE device/path PIN9988",new COMException("PRIVATE",unchecked((int)0x80040154)));
 private static Task Hello(Stream stream)=>HostFrame.WriteAsync(stream,3,"{\"protocol\":1,\"pcmRate\":44100,\"channels\":2,\"bits\":16,\"codec\":\"mf-aac\",\"runtimeQualified\":false}"u8.ToArray(),default);
 private static Task Ack(Stream stream,int id)=>HostFrame.WriteAsync(stream,0,JsonSerializer.SerializeToUtf8Bytes(new{id,ok=true,error=(string?)null}),default);
 private sealed class Factory(ISessionPipeline pipeline):ISessionPipelineFactory{public ISessionPipeline Create()=>pipeline;}
 private sealed class ThrowingFactory:ISessionPipelineFactory{public ISessionPipeline Create()=>throw Fault();}
 private sealed class Catalog:IReceiverCatalog{public ResolvedReceiver Resolve(ReceiverId id)=>new(new(Id,"Synthetic",[Id],false,GroupEvidence.Unknown){Grouping=ReceiverGrouping.Single},[new(Id,"Synthetic",["192.0.2.1"],ImmutableDictionary<string,ushort>.Empty.Add("_airplay._tcp.local.",7000),ReceiverKind.Television,ImmutableDictionary<string,string>.Empty.Add("features","0x0,0x10300").Add("sf","0x8"),DateTimeOffset.UnixEpoch)]);}
 private sealed class Store:ICredentialStore
 {
  public bool FailPeer,FailController;public int Writes;
  public Task<byte[]?> LoadAsync(ReceiverId id,CancellationToken token){bool controller=id==NativeAudioHost.ControllerCredentialId;if(controller?FailController:FailPeer)throw Fault();object value=controller?new NativeAudioHost.StoredController("02:00:00:00:00:01",Guid.Empty.ToString(),Enumerable.Repeat((byte)1,32).ToArray()):new NativeAudioHost.StoredPeer("synthetic-private-peer",Enumerable.Repeat((byte)2,32).ToArray());return Task.FromResult<byte[]?>(JsonSerializer.SerializeToUtf8Bytes(value,new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase}));}
  public Task SaveAsync(ReceiverId id,ReadOnlyMemory<byte> secret,CancellationToken token){Writes++;throw new InvalidOperationException();}public Task DeleteAsync(ReceiverId id,CancellationToken token)=>throw new InvalidOperationException();
 }
 private sealed class Routing:IAudioRouting
 {public bool FailPrepare,Committed,Restored;public Task<RoutingLease> PrepareAsync(CancellationToken token)=>FailPrepare?Task.FromException<RoutingLease>(Fault()):Task.FromResult(new RoutingLease(Guid.NewGuid(),"roomflow:process-loopback"));public Task CommitAsync(RoutingLease lease,CancellationToken token){Committed=true;return Task.CompletedTask;}public Task RestoreAsync(RoutingLease lease,CancellationToken token){Restored=true;return Task.CompletedTask;}public Task RecoverAsync(CancellationToken token)=>throw new InvalidOperationException();}
 private sealed class Engine:IAirPlayEngine
 {public EngineCapabilities Capabilities=>new(true,true,true,true,"Synthetic");public Task PairAsync(ReceiverId id,CancellationToken token)=>throw new InvalidOperationException();public Task PrepareGroupAsync(SessionRequest request,AudioFormat format,CancellationToken token)=>Task.CompletedTask;public Task SendAudioAsync(AudioFrame frame,CancellationToken token)=>throw new InvalidOperationException();public Task<int> SetVolumeAsync(ReceiverId id,int value,CancellationToken token)=>throw new InvalidOperationException();public Task<DelayState> SetReceiverDelayAsync(ReceiverId id,ReceiverDelay delay,CancellationToken token=default)=>throw new InvalidOperationException();public Task StopAsync(CancellationToken token)=>Task.CompletedTask;}
 private sealed class FailedReadiness:ISystemAudioCapture,ISystemAudioCaptureReadiness
 {
  public Task Ready=>Task.FromException(Fault());
  public async IAsyncEnumerable<AudioFrame> StartAsync(string endpoint,AudioFormat format,[System.Runtime.CompilerServices.EnumeratorCancellation]CancellationToken token){await Task.Delay(Timeout.Infinite,token);yield break;}
  public Task StopAsync(CancellationToken token)=>Task.CompletedTask;
 }
 private sealed class Capture:ISystemAudioCapture
 {public IAsyncEnumerable<AudioFrame> StartAsync(string endpoint,AudioFormat format,CancellationToken token)=>throw new InvalidOperationException();public Task StopAsync(CancellationToken token)=>Task.CompletedTask;}
}
