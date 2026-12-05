using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using RoomFlow.App;
using RoomFlow.AirPlay.Runtime;
using RoomFlow.Application;
using RoomFlow.Core;
namespace RoomFlow.Tests;
public sealed class PreparationClockDiagnosticsTests
{
 private static readonly ReceiverId Pair=new("pair-synthetic"),A=new("device:001122334455"),B=new("device:001122334466");
 [Fact]public async Task ActualRustClockFrameSurvivesFailedPrepareCleanupAndManualExportUntilNewAttempt()
 {
  byte[] frame=Convert.FromHexString(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"fixtures","native-clock-30.hex")));
  var(app,native)=GuardianControlTests.MemoryPipe.Pair();var connection=new NativeHostConnection(app,app);
  var host=new NativeAudioHost(new Catalog(),new NoCredentials(),connection,()=>{native.Dispose();return Task.CompletedTask;});
  var routing=new Routing();var pipeline=new AudioSessionPipeline(host,host,routing);var coordinator=new SessionCoordinator(new Factory(pipeline,new TestSessionPipeline()));
  Task producer=Produce(native,frame,2);
  Assert.Equal(SessionStartResult.Failed,await coordinator.StartAsync(new([new(Pair,new(100,25))])).WaitAsync(TimeSpan.FromSeconds(5)));await producer;
  Assert.True(routing.Restored);Assert.False(routing.Committed);var state=coordinator.GetTelemetry(Pair)!;Assert.NotNull(state);Assert.Equal(2,state.PreparationClock.Length);Assert.False(state.PreparationClock[0].Qualified);Assert.False(state.PreparationClock[0].AnnounceBindingFresh);Assert.Equal(3,state.PreparationClock[0].FreshSamples);Assert.True(state.PreparationClock[0].ClockActivityFresh);Assert.False(state.PreparationClock[1].Observed);Assert.Equal(3,state.PreparationClock[0].SyncSeen);Assert.Equal(1,state.PreparationClock[1].TrackedClocks);
  var row=new ReceiverRowViewModel(new(Pair,"Synthetic pair",[A,B],false,GroupEvidence.ProtocolAdvertisement),()=>{},_=>{});row.SetTelemetry(state);Assert.Contains("Clock preparation timed out",row.PlaybackText);
  var diagnostics=new SanitizedDiagnostics();diagnostics.Update(coordinator.Snapshot,[state]);using var exported=new MemoryStream();await diagnostics.ExportSanitizedAsync(exported,default);string json=Encoding.UTF8.GetString(exported.ToArray());Assert.Contains("freshSamples",json);Assert.DoesNotContain("001122",json);Assert.DoesNotContain("192.0.2",json);Assert.DoesNotContain("pair-synthetic",json);using var doc=JsonDocument.Parse(json);Assert.Equal(2,doc.RootElement.GetProperty("rooms")[0].GetProperty("preparationClock").GetArrayLength());Assert.False(doc.RootElement.GetProperty("rooms")[0].GetProperty("preparationClock")[0].GetProperty("announceBindingFresh").GetBoolean());
  await coordinator.StartAsync(new([new(Pair,new(100,25))]));Assert.Null(coordinator.GetTelemetry(Pair));await coordinator.CloseAsync();
 }
 [Fact]public async Task IndividualTargetUsesExactlyOneExistingNativePhysicalMemberWithoutChangingPairing()
 {
  var(app,native)=GuardianControlTests.MemoryPipe.Pair();var connection=new NativeHostConnection(app,app);var host=new NativeAudioHost(new Catalog(),new NoCredentials(),connection,()=>{native.Dispose();return Task.CompletedTask;});
  Task producer=Produce(native,null,1);await host.PrepareGroupAsync(new([new(A,new(100,25))]),AudioSessionPipeline.StreamFormat,default);await host.StopAsync(default);await producer;
 }

 [Fact]public async Task ActualMeasuredSenderRolePassesStrictReaderWithoutInventedForeignSamplesAndExportsAnonymously(){byte[] frame=Convert.FromHexString(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"fixtures","native-sender-clock-30.hex")));var(app,native)=GuardianControlTests.MemoryPipe.Pair();var connection=new NativeHostConnection(app,app);connection.ExpectLogicalIds([1],new Dictionary<uint,int>{{1,1}});await HostFrame.WriteAsync(native,3,"{\"protocol\":1,\"pcmRate\":44100,\"channels\":2,\"bits\":16,\"codec\":\"mf-aac\",\"runtimeQualified\":false}"u8.ToArray(),default);Task call=connection.CallPrepareAsync(new{op="prepare"},default,TimeSpan.FromSeconds(2));_=await HostFrame.ReadAsync(native,default);await native.WriteAsync(frame);await HostFrame.WriteAsync(native,0,JsonSerializer.SerializeToUtf8Bytes(new{id=1,ok=true,error=(string?)null}),default);await call;var member=Assert.Single(connection.ClockState(1));Assert.True(member.Qualified);Assert.False(member.Observed);Assert.Equal(ReceiverTimingRole.LocalSender,member.TimingRole);Assert.Equal(3,member.ProbeAnswered);Assert.Equal(0,member.Samples);var diagnostics=new SanitizedDiagnostics();diagnostics.Update(SessionSnapshot.Initial,[new(false,0,0,true,0,0,0,0,0,0,0,[member])]);using var export=new MemoryStream();await diagnostics.ExportSanitizedAsync(export,default);using var json=JsonDocument.Parse(export.ToArray());var item=json.RootElement.GetProperty("rooms")[0].GetProperty("preparationClock")[0];Assert.Equal("LocalSender",item.GetProperty("timingRole").GetString());Assert.Equal(3,item.GetProperty("probeAnswered").GetInt32());Assert.False(item.GetProperty("observed").GetBoolean());Assert.DoesNotContain("192.0.2",Encoding.UTF8.GetString(export.ToArray()));native.Dispose();}
 private static async Task Produce(Stream native,byte[]? clock,int expectedMembers)
 {
  await HostFrame.WriteAsync(native,3,"{\"protocol\":1,\"pcmRate\":44100,\"channels\":2,\"bits\":16,\"codec\":\"mf-aac\",\"runtimeQualified\":false}"u8.ToArray(),default);
  using(var request=JsonDocument.Parse((await HostFrame.ReadAsync(native,default)).Bytes))
  {
   var command=request.RootElement.GetProperty("command");Assert.Equal("prepare",command.GetProperty("op").GetString());Assert.Equal(expectedMembers,command.GetProperty("groups")[0].GetProperty("members").GetArrayLength());
   if(clock is not null)await native.WriteAsync(clock);
   await HostFrame.WriteAsync(native,0,JsonSerializer.SerializeToUtf8Bytes(new{id=1,ok=clock is null,error=clock is null?null:"receiver-clock-unqualified"}),default);
  }
  using(var stop=JsonDocument.Parse((await HostFrame.ReadAsync(native,default)).Bytes)){Assert.Equal("stop",stop.RootElement.GetProperty("command").GetProperty("op").GetString());await HostFrame.WriteAsync(native,0,JsonSerializer.SerializeToUtf8Bytes(new{id=2,ok=true,error=(string?)null}),default);}
 }
 private sealed class Catalog:IReceiverCatalog
 {
  public ResolvedReceiver Resolve(ReceiverId id)=>new(new(id,"Synthetic",id==Pair?[A,B]:[A],false,id==Pair?GroupEvidence.ProtocolAdvertisement:GroupEvidence.Unknown){Grouping=id==Pair?ReceiverGrouping.AdvertisedPair:ReceiverGrouping.Single},id==Pair?[Physical(A,"192.0.2.1"),Physical(B,"192.0.2.2")]:[Physical(A,"192.0.2.1")]);
  private static ReceiverDescriptor Physical(ReceiverId id,string address)=>new(id,"Synthetic",[address],ImmutableDictionary<string,ushort>.Empty.Add("_airplay._tcp.local.",7000),ReceiverKind.Speaker,ImmutableDictionary<string,string>.Empty.Add("features","0x0,0x10300"),DateTimeOffset.UnixEpoch){IdentityEvidence=ReceiverIdentityEvidence.AdvertisedDeviceId};
 }
 private sealed class NoCredentials:ICredentialStore{public Task<byte[]?> LoadAsync(ReceiverId id,CancellationToken token)=>Task.FromResult<byte[]?>(null);public Task SaveAsync(ReceiverId id,ReadOnlyMemory<byte> value,CancellationToken token)=>throw new InvalidOperationException();public Task DeleteAsync(ReceiverId id,CancellationToken token)=>throw new InvalidOperationException();}
 private sealed class Factory(params ISessionPipeline[] pipelines):ISessionPipelineFactory{private int _next;public ISessionPipeline Create()=>pipelines[_next++];}
 private sealed class Routing:IAudioRouting{public bool Restored,Committed;public Task<RoutingLease> PrepareAsync(CancellationToken token)=>Task.FromResult(new RoutingLease(Guid.NewGuid(),"roomflow:process-loopback"));public Task CommitAsync(RoutingLease lease,CancellationToken token){Committed=true;return Task.CompletedTask;}public Task RestoreAsync(RoutingLease lease,CancellationToken token){Restored=true;return Task.CompletedTask;}public Task RecoverAsync(CancellationToken token)=>throw new InvalidOperationException();}
}
