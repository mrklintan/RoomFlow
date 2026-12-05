using System.Collections.Immutable;
using RoomFlow.Application;
using RoomFlow.Core;
namespace RoomFlow.Tests;
public sealed class ExplicitSessionStartTests
{
 private static readonly ReceiverId Id=new("synthetic-device");
 [Theory][InlineData("cancel")][InlineData("intent")][InlineData("reject")]
 public async Task LateAuthorizationCannotContinueAfterStopChangedIntentOrRejection(string change)
 {
  var catalog=new Catalog();var auth=new Authorization();var pipeline=new TestSessionPipeline();var coordinator=new SessionCoordinator(pipeline);using var stop=new CancellationTokenSource();bool current=true;int controls=0;
  var start=new ExplicitSessionStart(catalog,auth,coordinator).RunAsync(new([new(Id,new(100,25))]),()=>current,()=>{controls++;return Task.CompletedTask;},stop.Token);
  await auth.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));Assert.Empty(pipeline.Calls);
  switch(change){case "cancel":stop.Cancel();break;case "intent":current=false;break;case "reject":auth.Reject=true;break;}
  auth.Release.SetResult();if(change is "cancel" or "intent")await Assert.ThrowsAnyAsync<OperationCanceledException>(async()=>await start.WaitAsync(TimeSpan.FromSeconds(3)));else await Assert.ThrowsAsync<RoomFlowException>(async()=>await start.WaitAsync(TimeSpan.FromSeconds(3)));Assert.Empty(pipeline.Calls);Assert.Equal(0,controls);
 }
 [Fact]public async Task DiscoveryEndpointRefreshDuringAuthorizationContinuesOriginalStartOnce()
 {
  var catalog=new Catalog();var auth=new Authorization();var pipeline=new TestSessionPipeline();var coordinator=new SessionCoordinator(pipeline);int controls=0;
  var start=new ExplicitSessionStart(catalog,auth,coordinator).RunAsync(new([new(Id,new(100,25))]),()=>true,()=>{controls++;return Task.CompletedTask;},default);
  await auth.Entered.Task;catalog.Changed=true;catalog.Renamed=true;auth.Release.SetResult();Assert.Equal(SessionStartResult.Started,await start);Assert.Equal(1,pipeline.CreateCount);Assert.Equal(1,controls);await coordinator.CloseAsync();
 }
 [Fact]public void ActualPinDialogIsVisibleTextOnlyWithKeyboardValidationAndClearOnClose()
 {
  string code=File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"ProductionReceiverPinPrompt.txt"));Assert.Contains("new Wpf.TextBox",code);Assert.DoesNotContain("PasswordBox",code);Assert.Contains("pinEntry.Text.Trim()",code);Assert.Contains("IsCancel = true",code);Assert.Contains("IsDefault = true",code);Assert.Contains("char.IsAsciiDigit",code);Assert.Contains("dialog.Closed +=",code);Assert.Contains("finally { pinEntry.Clear(); }",code);
 }
 [Theory][InlineData("during",PreparationCheckpoint.DuringAuthorization)]
 public async Task PreCoordinatorRejectionRetainsItsActualCheckpointThroughTheProductionDiagnosticsInput(string when,PreparationCheckpoint checkpoint)
 {
  var catalog=new Catalog();IReceiverCatalog contract=catalog;var expected=contract.ResolveSelection([Id]);var auth=new Authorization();var pipeline=new TestSessionPipeline();var coordinator=new SessionCoordinator(pipeline);var start=new ExplicitSessionStart(catalog,auth,coordinator);
  if(when=="during")auth.AfterWait=()=>{catalog.Changed=true;contract.EnsureCurrentSelection(expected);};
  var running=start.RunAsync(new([new(Id,new(100,25))]),()=>true,()=>{if(when=="controls")catalog.Changed=true;return Task.CompletedTask;},default);
  await auth.Entered.Task;if(when=="after")catalog.Changed=true;auth.Release.SetResult();var failure=await Assert.ThrowsAsync<RoomFlowException>(async()=>await running.WaitAsync(TimeSpan.FromSeconds(3)));
  Assert.Equal(checkpoint,failure.PreparationCheckpoint);Assert.Equal(ReceiverTargetChange.EndpointInventory,failure.TargetChange);Assert.Equal(checkpoint,start.PreparationFailure!.PreparationCheckpoint);Assert.False(start.CoordinatorRequested);Assert.Empty(pipeline.Calls);
  // The coordinator still belongs to an older attempt. Current explicit Start must
  // override its errors/retained frames even when a periodic VM update runs again.
  var previous=SessionSnapshot.Initial with{Phase=SessionPhase.Faulted,Selected=[Id],Errors=[new(ErrorCode.UnsupportedReceiver,"Old private receiver",PreparationCheckpoint.AfterReceiverPrepare,ReceiverTargetChange.ServiceAdvertisement)]};
  var diagnostics=new SanitizedDiagnostics();diagnostics.Update(previous,[new(true,20,0,true,1024,50,1000,1,1,100,0)],explicitStart:start);
  using(var output=new MemoryStream()){await diagnostics.ExportSanitizedAsync(output,default);using var json=System.Text.Json.JsonDocument.Parse(output.ToArray());var root=json.RootElement;Assert.Equal(checkpoint.ToString(),root.GetProperty("preparationFailure").GetProperty("checkpoint").GetString());Assert.Equal("EndpointInventory",root.GetProperty("preparationFailure").GetProperty("targetChange").GetString());Assert.Empty(root.GetProperty("rooms").EnumerateArray());Assert.Equal(0,root.GetProperty("activeCount").GetInt32());Assert.DoesNotContain("Old private receiver",System.Text.Encoding.UTF8.GetString(output.ToArray()));}
  var nextAuth=new Authorization();var next=new ExplicitSessionStart(catalog,nextAuth,coordinator);var nextTask=next.RunAsync(new([new(Id,new(100,25))]),()=>false,()=>Task.CompletedTask,default);await nextAuth.Entered.Task;
  diagnostics.Update(previous,[new(true,20,0,true,1024,50,1000,1,1,100,0)],explicitStart:next);using(var output=new MemoryStream()){await diagnostics.ExportSanitizedAsync(output,default);using var json=System.Text.Json.JsonDocument.Parse(output.ToArray());Assert.Equal(System.Text.Json.JsonValueKind.Null,json.RootElement.GetProperty("preparationFailure").ValueKind);Assert.Empty(json.RootElement.GetProperty("rooms").EnumerateArray());}
  nextAuth.Release.SetResult();await Assert.ThrowsAnyAsync<OperationCanceledException>(async()=>await nextTask);await coordinator.CloseAsync();
 }
 [Fact]public void ActualViewModelKeepsAndExportsTheExplicitAttemptUsedForStart()
 {
  string source=File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"ProductionMainWindowViewModel.txt"));Assert.Contains("_explicitStart = start;",source);Assert.Contains("await start.RunAsync(request",source);Assert.Contains("_authorization?.LastAttempt,_explicitStart)",source);
 }
 private sealed class Authorization:IReceiverAuthorization
 {
  public TaskCompletionSource Entered{get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);public TaskCompletionSource Release{get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);public bool Reject;public Action? AfterWait;public bool CleanupPending=>false;
  public async Task EnsureForStartAsync(IEnumerable<ReceiverId> receivers,CancellationToken token){Entered.SetResult();await Release.Task;AfterWait?.Invoke();if(Reject)throw new RoomFlowException(ErrorCode.PairingRejected,"Synthetic rejection");}
  public Task AuthorizeAsync(ReceiverId receiver,CancellationToken token)=>throw new InvalidOperationException();public Task StopAsync(CancellationToken token)=>Task.CompletedTask;
 }
 private sealed class Catalog:IReceiverCatalog
 {
  public bool Changed,Renamed;
  public ResolvedReceiver Resolve(ReceiverId id)=>new(new(Id,Renamed?"Renamed":"Original",[Id],false,GroupEvidence.Unknown){Grouping=ReceiverGrouping.Single},[new(Id,"Synthetic",[Changed?"192.0.2.2":"192.0.2.1"],ImmutableDictionary<string,ushort>.Empty.Add("_airplay._tcp.local.",7000),ReceiverKind.Speaker,ImmutableDictionary<string,string>.Empty,DateTimeOffset.UnixEpoch.AddSeconds(Renamed?20:0))]);
 }
}
