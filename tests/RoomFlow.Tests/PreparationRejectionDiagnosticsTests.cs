using System.Collections.Immutable;
using System.Text.Json;
using RoomFlow.AirPlay.Runtime;
using RoomFlow.Application;
using RoomFlow.Core;
namespace RoomFlow.Tests;
public sealed class PreparationRejectionDiagnosticsTests
{
 private static readonly ReceiverId Id=new("synthetic-private-device");
 [Fact]public async Task QualifiedClockThenChangedTargetRejectsBeforeCaptureAndRetainsAnonymousReasonWithoutStaleActive()
 {
  var catalog=new Catalog();var(app,native)=GuardianControlTests.MemoryPipe.Pair();var connection=new NativeHostConnection(app,app);
  var host=new NativeAudioHost(catalog,new MissingStore(),connection,()=>{native.Dispose();return Task.CompletedTask;});
  var routing=new Routing();var coordinator=new SessionCoordinator(new Factory(new AudioSessionPipeline(host,host,routing,catalog),new TestSessionPipeline()));
  var producer=Produce(native,catalog);Assert.Equal(SessionStartResult.Failed,await coordinator.StartAsync(new([new(Id,new(100,25))])).WaitAsync(TimeSpan.FromSeconds(4)));await producer;
  var snapshot=coordinator.Snapshot;Assert.Equal(SessionPhase.Faulted,snapshot.Phase);Assert.Empty(snapshot.Active);Assert.False(snapshot.RoutingOwned);Assert.False(snapshot.CleanupPending);Assert.False(routing.Committed);Assert.True(routing.Restored);
  var error=Assert.Single(snapshot.Errors);Assert.Equal(ErrorCode.UnsupportedReceiver,error.Code);Assert.Equal(PreparationCheckpoint.AfterReceiverPrepare,error.PreparationCheckpoint);Assert.Equal(ReceiverTargetChange.AuthenticationAdvertisement,error.TargetChange);
  var telemetry=coordinator.GetTelemetry(Id)!;Assert.NotNull(telemetry);Assert.False(telemetry.Active);Assert.True(Assert.Single(telemetry.PreparationClock).Qualified);Assert.Equal(0,telemetry.InputFrames);
  var diagnostics=new SanitizedDiagnostics();diagnostics.Update(snapshot,[telemetry]);using var output=new MemoryStream();await diagnostics.ExportSanitizedAsync(output,default);using(var json=JsonDocument.Parse(output.ToArray())){var root=json.RootElement;Assert.Equal("AfterReceiverPrepare",root.GetProperty("preparationFailure").GetProperty("checkpoint").GetString());Assert.Equal("AuthenticationAdvertisement",root.GetProperty("preparationFailure").GetProperty("targetChange").GetString());Assert.False(root.GetProperty("rooms")[0].GetProperty("active").GetBoolean());}
  Assert.DoesNotContain("synthetic-private-device",System.Text.Encoding.UTF8.GetString(output.ToArray()));Assert.DoesNotContain("192.0.2.",System.Text.Encoding.UTF8.GetString(output.ToArray()));
  Assert.Equal(SessionStartResult.Started,await coordinator.StartAsync(new([new(Id,new(100,25))])));Assert.Null(coordinator.GetTelemetry(Id));diagnostics.Update(coordinator.Snapshot,[]);using var next=new MemoryStream();await diagnostics.ExportSanitizedAsync(next,default);using var nextJson=JsonDocument.Parse(next.ToArray());Assert.Equal(JsonValueKind.Null,nextJson.RootElement.GetProperty("preparationFailure").ValueKind);await coordinator.CloseAsync();
 }
 [Theory][InlineData(ReceiverTargetChange.EndpointInventory)][InlineData(ReceiverTargetChange.IdentityOrKind)][InlineData(ReceiverTargetChange.AuthenticationAdvertisement)][InlineData(ReceiverTargetChange.ServiceAdvertisement)]
 public void ActualSnapshotComparisonKeepsStrictTargetGatesAndClassifiesOnlyAnonymousFacts(ReceiverTargetChange expected)
 {
  var catalog=new Catalog();IReceiverCatalog contract=catalog;var before=contract.ResolveSelection([Id]);var physical=catalog.Physical;
  catalog.Physical=expected switch{ReceiverTargetChange.EndpointInventory=>physical with{Addresses=["192.0.2.2"]},ReceiverTargetChange.IdentityOrKind=>physical with{ConflictingGroupMembership=true},ReceiverTargetChange.AuthenticationAdvertisement=>physical with{AdvertisedCapabilities=physical.AdvertisedCapabilities.SetItem("sf","0x8")},_=>physical with{Services=[new("_airplay._tcp.local.","Synthetic","synthetic.local.",1,7000,["192.0.2.1"],ImmutableDictionary<string,string>.Empty,DateTimeOffset.UnixEpoch,DateTimeOffset.UnixEpoch.AddMinutes(1))]}};
  var failure=Assert.Throws<RoomFlowException>(()=>contract.EnsureCurrentSelection(before,PreparationCheckpoint.BeforeRoutingCommit));Assert.Equal(expected,failure.TargetChange);Assert.Equal(PreparationCheckpoint.BeforeRoutingCommit,failure.PreparationCheckpoint);
  catalog.Physical=physical with{DisplayName="Rename",LastSeen=DateTimeOffset.UtcNow};contract.EnsureCurrentSelection(before);
 }
 private static async Task Produce(Stream native,Catalog catalog)
 {
  await HostFrame.WriteAsync(native,3,"{\"protocol\":1,\"pcmRate\":44100,\"channels\":2,\"bits\":16,\"codec\":\"mf-aac\",\"runtimeQualified\":false}"u8.ToArray(),default);
  using(var request=JsonDocument.Parse((await HostFrame.ReadAsync(native,default)).Bytes))Assert.Equal("prepare",request.RootElement.GetProperty("command").GetProperty("op").GetString());
  await HostFrame.WriteAsync(native,8,JsonSerializer.SerializeToUtf8Bytes(new{id=1,members=new[]{new{logical=1,member=1,observed=true,samples=3,fresh_samples=3,clock_activity_fresh=true,qualified=true,tracked_clocks=1,stage=0,sync_seen=9,follow_up_seen=9,one_step_seen=0,announce_binding_fresh=true,timing_role=1,probe_seen=0,probe_answered=0,fresh_probe_samples=0,probe_settled=false,sender_clock_advertised=false}}}),default);
  await HostFrame.WriteAsync(native,6,JsonSerializer.SerializeToUtf8Bytes(new{sequence=0,groups=new[]{new{logical=1,active=true,volume=20,generation=0,applied_ms=0,settled=true,input_frames=0,nonzero_samples=0,peak=0,encoded_units=0,sent_units=0,sent_bytes=0,fault=0}}}),default);
  catalog.Physical=catalog.Physical with{AdvertisedCapabilities=catalog.Physical.AdvertisedCapabilities.SetItem("sf","0x8")};await HostFrame.WriteAsync(native,0,JsonSerializer.SerializeToUtf8Bytes(new{id=1,ok=true,error=(string?)null}),default);
  using(var request=JsonDocument.Parse((await HostFrame.ReadAsync(native,default)).Bytes))Assert.Equal("stop",request.RootElement.GetProperty("command").GetProperty("op").GetString());await HostFrame.WriteAsync(native,0,JsonSerializer.SerializeToUtf8Bytes(new{id=2,ok=true,error=(string?)null}),default);
 }
 private sealed class Factory(params ISessionPipeline[] pipelines):ISessionPipelineFactory{private int _next;public ISessionPipeline Create()=>pipelines[_next++];}
 private sealed class Catalog:IReceiverCatalog
 {
  public ReceiverDescriptor Physical=new(Id,"Synthetic",["192.0.2.1"],ImmutableDictionary<string,ushort>.Empty.Add("_airplay._tcp.local.",7000),ReceiverKind.Speaker,ImmutableDictionary<string,string>.Empty.Add("features","0x0,0x10300"),DateTimeOffset.UnixEpoch);
  public ResolvedReceiver Resolve(ReceiverId id)=>new(new(Id,"Synthetic",[Id],false,GroupEvidence.Unknown){Grouping=ReceiverGrouping.Single},[Physical]);
 }
 private sealed class Routing:IAudioRouting
 {public bool Committed,Restored;public Task<RoutingLease> PrepareAsync(CancellationToken token)=>Task.FromResult(new RoutingLease(Guid.NewGuid(),"roomflow:process-loopback"));public Task CommitAsync(RoutingLease lease,CancellationToken token){Committed=true;return Task.CompletedTask;}public Task RestoreAsync(RoutingLease lease,CancellationToken token){Restored=true;return Task.CompletedTask;}public Task RecoverAsync(CancellationToken token)=>throw new InvalidOperationException();}
 private sealed class MissingStore:ICredentialStore
 {public Task<byte[]?> LoadAsync(ReceiverId id,CancellationToken token)=>Task.FromResult<byte[]?>(null);public Task SaveAsync(ReceiverId id,ReadOnlyMemory<byte> secret,CancellationToken token)=>throw new InvalidOperationException();public Task DeleteAsync(ReceiverId id,CancellationToken token)=>throw new InvalidOperationException();}
}
