using System.Collections.Immutable;
using System.Text.Json;
using System.Xml.Linq;
using RoomFlow.App;
using RoomFlow.AirPlay.Runtime;
using RoomFlow.Application;
using RoomFlow.Core;
namespace RoomFlow.Tests;
public sealed class TerminalSignalDiagnosticsTests
{
 private static readonly ReceiverId Id=new("device:AABBCCDDEEFF");
 [Fact]public async Task ActualRustTerminalFramesSurviveReaderPipelineCleanupCoordinatorAndVisibleRowUntilNewSession()
 {
  byte[] terminal=Convert.FromHexString(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"fixtures","native-terminal-17.hex")));
  var(app,native)=GuardianControlTests.MemoryPipe.Pair();var connection=new NativeHostConnection(app,app);
  var host=new NativeAudioHost(new Catalog(),new MissingStore(),connection,()=>{native.Dispose();return Task.CompletedTask;});
  var routing=new Routing();var pipeline=new AudioSessionPipeline(host,host,routing);
  var factory=new Factory(pipeline,new TestSessionPipeline());var coordinator=new SessionCoordinator(factory);
  var emit=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
  Task producer=Produce(native,terminal,emit.Task);
  Assert.Equal(SessionStartResult.Started,await coordinator.StartAsync(Request()).WaitAsync(TimeSpan.FromSeconds(3)));
  emit.SetResult();await producer;
  using(var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(3))){while(coordinator.Snapshot.Phase!=SessionPhase.Faulted||coordinator.Snapshot.CleanupPending)await Task.Delay(5,timeout.Token);}
  var state=coordinator.GetTelemetry(Id)!;Assert.NotNull(state);Assert.False(state.Active);Assert.Equal(3,state.Fault);
  Assert.Equal(1024,state.InputFrames);Assert.Equal(100,state.NonzeroSamples);Assert.Equal(12000,state.Peak);Assert.Equal(1,state.EncodedUnits);Assert.Equal(1,state.SentUnits);Assert.True(routing.Restored);Assert.Empty(coordinator.Snapshot.Active);
  var row=new ReceiverRowViewModel(new(Id,"Synthetic",[Id],false,GroupEvidence.Unknown),()=>{},_=>{});row.SetTelemetry(state);Assert.Contains("path fault 3",row.SignalText);Assert.Contains("MF 1",row.SignalText);
  await coordinator.StartAsync(Request());Assert.Null(coordinator.GetTelemetry(Id));row.SetTelemetry(coordinator.GetTelemetry(Id));Assert.DoesNotContain("fault 3",row.SignalText);await coordinator.CloseAsync();
 }
 [Fact]public void ActualProductionXamlBindsBothDiagnosisAndAuthorizationAndNamesPinAction()
 {
  var document=XDocument.Load(Path.Combine(AppContext.BaseDirectory,"ProductionMainWindow.xaml"));XNamespace ui="http://schemas.microsoft.com/winfx/2006/xaml/presentation";
  var template=document.Descendants(ui+"ListBox.ItemTemplate").Single();
  Assert.Contains(template.Descendants(ui+"TextBlock"),element=>(string?)element.Attribute("Text")=="{Binding SignalText}");
  Assert.Contains(template.Descendants(ui+"TextBlock"),element=>(string?)element.Attribute("Text")=="{Binding AuthorizationText}");
  Assert.Contains(template.Descendants(ui+"Button"),element=>((string?)element.Attribute("Content"))?.Contains("PIN",StringComparison.Ordinal)==true);
  Assert.Contains(template.Descendants(ui+"TextBlock"),element=>(string?)element.Attribute("Text")=="{Binding PlaybackText}");
  Assert.Contains(document.Descendants(ui+"Button"),element=>(string?)element.Attribute("Click")=="OnExportDiagnosticsClick");
  Assert.Contains(document.Descendants(ui+"TextBlock"),element=>(string?)element.Attribute("Text")=="{Binding PreferencesNotice}");
 }
 private static SessionRequest Request()=>new([new(Id,new(100,25))]);
 private static async Task Produce(Stream native,byte[] terminal,Task emit)
 {
  await HostFrame.WriteAsync(native,3,"{\"protocol\":1,\"pcmRate\":44100,\"channels\":2,\"bits\":16,\"codec\":\"mf-aac\",\"runtimeQualified\":false}"u8.ToArray(),default);
  for(int id=1;id<=2;id++){using var request=JsonDocument.Parse((await HostFrame.ReadAsync(native,default)).Bytes);Assert.Equal(id==1?"prepare":"capture_start",request.RootElement.GetProperty("command").GetProperty("op").GetString());await HostFrame.WriteAsync(native,0,JsonSerializer.SerializeToUtf8Bytes(new{id,ok=true,error=(string?)null}),default);}
  await emit;await native.WriteAsync(terminal);await native.FlushAsync();
 }
 private sealed class Factory(params ISessionPipeline[] pipelines):ISessionPipelineFactory{private int _next;public ISessionPipeline Create()=>pipelines[_next++];}
 private sealed class Routing:IAudioRouting
 {public bool Restored;public Task<RoutingLease> PrepareAsync(CancellationToken token)=>Task.FromResult(new RoutingLease(Guid.NewGuid(),"roomflow:process-loopback"));public Task CommitAsync(RoutingLease lease,CancellationToken token)=>Task.CompletedTask;public Task RestoreAsync(RoutingLease lease,CancellationToken token){Restored=true;return Task.CompletedTask;}public Task RecoverAsync(CancellationToken token)=>throw new InvalidOperationException();}
 private sealed class Catalog:IReceiverCatalog{public ResolvedReceiver Resolve(ReceiverId logical)=>new(new(Id,"Synthetic",[Id],false,GroupEvidence.Unknown){Grouping=ReceiverGrouping.Single},[new ReceiverDescriptor(Id,"Synthetic",["192.0.2.1"],ImmutableDictionary<string,ushort>.Empty.Add("_airplay._tcp.local.",7000),ReceiverKind.Speaker,ImmutableDictionary<string,string>.Empty.Add("features","0x0,0x10300"),DateTimeOffset.UnixEpoch)]);}
 private sealed class MissingStore:ICredentialStore
 {public Task<byte[]?> LoadAsync(ReceiverId id,CancellationToken token)=>Task.FromResult<byte[]?>(null);public Task SaveAsync(ReceiverId id,ReadOnlyMemory<byte> secret,CancellationToken token)=>throw new InvalidOperationException();public Task DeleteAsync(ReceiverId id,CancellationToken token)=>throw new InvalidOperationException();}
}
