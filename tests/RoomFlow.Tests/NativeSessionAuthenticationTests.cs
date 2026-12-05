using System.Collections.Immutable;
using System.Text.Json;
using RoomFlow.AirPlay.Runtime;
using RoomFlow.Core;
using RoomFlow.Application;
namespace RoomFlow.Tests;
public sealed class NativeSessionAuthenticationTests
{
 private static readonly ReceiverId Id=new("device:AABBCCDDEEFF");
 [Fact]public async Task ScreenlessHomePodPrepareUsesEncryptedSessionWithoutControllerOrPinSetup()
 {
  var(app,native)=GuardianControlTests.MemoryPipe.Pair();var connection=new NativeHostConnection(app,app);var store=new MissingStore();
  var host=new NativeAudioHost(new Catalog(),store,connection,()=>Task.CompletedTask);await Hello(native);
  Task prepare=host.PrepareGroupAsync(new SessionRequest([new(Id,new(100,25))]),NativeHostConnection.Format,default);
  using var request=JsonDocument.Parse((await HostFrame.ReadAsync(native,default)).Bytes);var member=request.RootElement.GetProperty("command").GetProperty("groups")[0].GetProperty("members")[0];
  Assert.Equal("session",member.GetProperty("authentication").GetProperty("mode").GetString());Assert.Equal(ReceiverAudioPolicy.BufferedPtp,member.GetProperty("advertised_features").GetUInt64()&ReceiverAudioPolicy.BufferedPtp);Assert.False(member.TryGetProperty("require_foreign_clock",out _));
  Assert.False(member.GetProperty("authentication").TryGetProperty("ltpk",out _));Assert.Equal([Id],store.Reads);Assert.Equal(0,store.Writes);
  await Ack(native,1);await prepare;
  Assert.Null(host.GetTelemetry(Id));
  await HostFrame.WriteAsync(native,6,JsonSerializer.SerializeToUtf8Bytes(new{sequence=0,groups=new[]{new{logical=1,active=true,volume=25,generation=0,applied_ms=0,settled=true,input_frames=1024,nonzero_samples=100,peak=12000,encoded_units=1,sent_units=1,sent_bytes=250,fault=0}}}),default);
  using(var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(3))){while(host.GetTelemetry(Id) is null)await Task.Delay(5,timeout.Token);}
  var telemetry=host.GetTelemetry(Id)!;Assert.Equal(25,telemetry.Volume);Assert.Equal(100,telemetry.NonzeroSamples);Assert.Equal(1,telemetry.EncodedUnits);Assert.Equal(1,telemetry.SentUnits);
  Task cleanup=host.DisposeAsync().AsTask();_=await HostFrame.ReadAsync(native,default);await Ack(native,2);native.Dispose();await cleanup;
 }
 [Fact]public async Task ClickingScreenlessSessionInfoDoesNotPromptPersistOrStartHost()
 {
  var store=new MissingStore();int starts=0;var prompt=new Prompt();
  await using var service=new ControllerAuthorizationService(new Catalog(),store,prompt,"unused","unused",()=>{starts++;throw new InvalidOperationException();});
  Assert.Equal(ReceiverAuthorizationMode.EncryptedSession,service.GetInfo(Id).Mode);await service.AuthorizeAsync(Id,default);await service.EnsureForStartAsync([Id],default);
  Assert.Equal(0,starts);Assert.Equal(0,prompt.Calls);Assert.Empty(store.Reads);Assert.Equal(0,store.Writes);
 }
 [Fact]public async Task CorruptSavedAuthorizationCannotDowngradeToSessionOrSendPrepare()
 {
  var(app,native)=GuardianControlTests.MemoryPipe.Pair();var connection=new NativeHostConnection(app,app);var store=new MissingStore{Saved="invalid-json"u8.ToArray()};
  var host=new NativeAudioHost(new Catalog(),store,connection,()=>Task.CompletedTask);await Hello(native);
  await Assert.ThrowsAsync<RoomFlowException>(()=>host.PrepareGroupAsync(new SessionRequest([new(Id,new(100,25))]),NativeHostConnection.Format,default));
  Task cleanup=host.DisposeAsync().AsTask();using var request=JsonDocument.Parse((await HostFrame.ReadAsync(native,default)).Bytes);Assert.Equal("stop",request.RootElement.GetProperty("command").GetProperty("op").GetString());await Ack(native,1);native.Dispose();await cleanup;
 }
 [Fact]public async Task LocalSetupArtifactReferenceSurvivesActualHostFailureStopAndExport()
 {
  string root=Path.Combine(Path.GetTempPath(),"RoomFlow-setup-test-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
  try
  {
   var(app,native)=GuardianControlTests.MemoryPipe.Pair();var connection=new NativeHostConnection(app,app);
   var host=new NativeAudioHost(new Catalog(),new MissingStore(),connection,()=>Task.CompletedTask,investigationRoot:root);
   await Hello(native);
   string? directory=null;
   Task server=Task.Run(async()=>
   {
    using var request=JsonDocument.Parse((await HostFrame.ReadAsync(native,default)).Bytes);
    directory=request.RootElement.GetProperty("command").GetProperty("investigation_directory").GetString();
    Assert.NotNull(directory);Assert.StartsWith(root+Path.DirectorySeparatorChar,directory);
    await File.WriteAllTextAsync(Path.Combine(directory,"001-1-1-timing-setup.plist"),"<plist version=\"1.0\"><dict/></plist>");
    await HostFrame.WriteAsync(native,0,JsonSerializer.SerializeToUtf8Bytes(new{id=1,ok=false,error="receiver-clock-unqualified"}),default);
    using var stop=JsonDocument.Parse((await HostFrame.ReadAsync(native,default)).Bytes);Assert.Equal("stop",stop.RootElement.GetProperty("command").GetProperty("op").GetString());await Ack(native,2);native.Dispose();
   });
   var coordinator=new RoomFlow.Application.SessionCoordinator(new InvestigationFactory(new InvestigationPipeline(host)));
   Assert.Equal(SessionStartResult.Failed,await coordinator.StartAsync(new([new(Id,new(100,25))])).WaitAsync(TimeSpan.FromSeconds(3)));
   await coordinator.StopAsync();await server.WaitAsync(TimeSpan.FromSeconds(3));
   Assert.Equal(SessionPhase.Ready,coordinator.Snapshot.Phase);Assert.False(coordinator.Snapshot.CleanupPending);
   var diagnostics=new RoomFlow.Application.SanitizedDiagnostics();diagnostics.Update(coordinator.Snapshot,[]);
   using var export=new MemoryStream();await diagnostics.ExportSanitizedAsync(export,default);using var document=JsonDocument.Parse(export.ToArray());
   var reference=document.RootElement.GetProperty("preparationFailure").GetProperty("details").GetProperty("setupInvestigation");
   Assert.Equal(directory,reference.GetProperty("directory").GetString());Assert.True(reference.GetProperty("available").GetBoolean());Assert.Equal(1,reference.GetProperty("fileCount").GetInt32());
  }
  finally{Directory.Delete(root,true);}
 }
 private sealed class InvestigationFactory(ISessionPipeline pipeline):ISessionPipelineFactory{public ISessionPipeline Create()=>pipeline;}
 private sealed class InvestigationPipeline(NativeAudioHost host):ISessionPipeline
 {
  public bool RoutingOwned=>false;
  public Task PrepareAsync(SessionRequest request,CancellationToken token)=>host.PrepareGroupAsync(request,NativeHostConnection.Format,token);
  public Task StartAsync(CancellationToken token)=>throw new InvalidOperationException();
  public Task StopAsync(CancellationToken token)=>host.StopAsync(token);
  public Task RestoreAsync(CancellationToken token)=>Task.CompletedTask;
 }
 private static Task Hello(Stream stream)=>HostFrame.WriteAsync(stream,3,"{\"protocol\":1,\"pcmRate\":44100,\"channels\":2,\"bits\":16,\"codec\":\"mf-aac\",\"runtimeQualified\":false}"u8.ToArray(),default);
 private static Task Ack(Stream stream,int id)=>HostFrame.WriteAsync(stream,0,JsonSerializer.SerializeToUtf8Bytes(new{id,ok=true,error=(string?)null}),default);
 private sealed class Prompt:IReceiverPinPrompt{public int Calls;public Task<string?> RequestAsync(string name,CancellationToken token){Calls++;throw new InvalidOperationException();}}
 private sealed class Catalog:IReceiverCatalog
 {public ResolvedReceiver Resolve(ReceiverId logical)=>new(new(Id,"Synthetic HomePod",[Id],false,GroupEvidence.Unknown){Grouping=ReceiverGrouping.Single},[new ReceiverDescriptor(Id,"Synthetic HomePod",["192.0.2.1"],ImmutableDictionary<string,ushort>.Empty.Add("_airplay._tcp.local.",7000),ReceiverKind.Speaker,ImmutableDictionary<string,string>.Empty.Add("features","0x0,0x10300").Add("sf","0x4"),DateTimeOffset.UnixEpoch)]);}
 private sealed class MissingStore:ICredentialStore,IAtomicCredentialStore
 {
  public List<ReceiverId> Reads {get;}=[];public int Writes;public byte[]? Saved;
  public Task<byte[]?> LoadAsync(ReceiverId id,CancellationToken token){Reads.Add(id);if(id==NativeAudioHost.ControllerCredentialId)throw new InvalidOperationException("No controller is required for encrypted session auth.");return Task.FromResult(Saved?.ToArray());}
  public Task SaveAsync(ReceiverId id,ReadOnlyMemory<byte> bytes,CancellationToken token){Writes++;throw new InvalidOperationException();}
  public Task DeleteAsync(ReceiverId id,CancellationToken token)=>throw new InvalidOperationException();
  public Task<bool> SaveIfMissingAsync(ReceiverId id,ReadOnlyMemory<byte> bytes,CancellationToken token)=>throw new InvalidOperationException();
  public Task<bool> IsEmptyAsync(CancellationToken token)=>throw new InvalidOperationException();
 }
}
