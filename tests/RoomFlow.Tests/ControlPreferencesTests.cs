using System.Collections.Immutable;
using System.Text;
using RoomFlow.App;
using RoomFlow.Application;
using RoomFlow.Core;
namespace RoomFlow.Tests;
public sealed class ControlPreferencesTests
{
 private static readonly ReceiverId Room=new("device:AABBCCDDEEFF");
 [Fact]public async Task AtomicRoundTripUsesStableHashedIdentityAndNeverPersistsSelectionOrConnection()
 {
  using var state=new State();var store=new JsonControlPreferencesStore(state.Path);var controller=new ControlPreferencesController(store);await controller.InitializeAsync();
  controller.SetMaster(45);controller.SetRoom(Room,new(80,125));await controller.FlushAsync();
  var reloaded=new ControlPreferencesController(new JsonControlPreferencesStore(state.Path));await reloaded.InitializeAsync();
  Assert.Equal(45,reloaded.MasterVolume);Assert.Equal(new(80,125),reloaded.For(Room));Assert.Equal(RoomControlPreference.Default,reloaded.For(new("other")));
  string json=File.ReadAllText(Path.Combine(state.Path,"controls-v1.json"));Assert.DoesNotContain("AABBCCDDEEFF",json);Assert.DoesNotContain("selected",json,StringComparison.OrdinalIgnoreCase);Assert.DoesNotContain("connect",json,StringComparison.OrdinalIgnoreCase);Assert.Empty(Directory.GetFiles(state.Path,"*.writing"));
 }
 [Fact]public void SavedControlsPreviewWithoutSelectionConfirmationCallbacksOrRefreshJumps()
 {
  int callbacks=0;var logical=new LogicalReceiver(Room,"Old name",[Room],false,GroupEvidence.Unknown){Grouping=ReceiverGrouping.Single};
  var row=new ReceiverRowViewModel(logical,()=>callbacks++,_=>callbacks++,new(80,125),45);
  Assert.False(row.Selected);Assert.Equal(0,callbacks);Assert.Equal(36,row.RequestedEffectivePercent);Assert.Equal(125,row.DelayMilliseconds);Assert.Equal("Level not yet confirmed",row.ConfirmedVolumeText);
  row.IndividualVolume=60;Assert.Equal(1,callbacks);row.Refresh(logical with{DisplayName="Renamed ATV"});Assert.Equal(60,row.IndividualVolume);Assert.Equal(125,row.DelayMilliseconds);Assert.False(row.Selected);Assert.Equal(1,callbacks);
 }
 [Fact]public void RetainedMeasurementsDoNotBecomeLiveVolumeConfirmation()
 {
  var logical=new LogicalReceiver(Room,"Synthetic",[Room],false,GroupEvidence.Unknown){Grouping=ReceiverGrouping.Single};
  var row=new ReceiverRowViewModel(logical,()=>{},_=>{});var measured=new ReceiverStreamTelemetry(true,55,0,true,100,50,1000,1,1,100,0);
  row.SetTelemetry(measured,false);Assert.Equal("Level not yet confirmed",row.ConfirmedVolumeText);Assert.Contains("Last session",row.PlaybackText);
  row.SetTelemetry(measured,true);Assert.Contains("55%",row.ConfirmedVolumeText);
 }
 [Theory]
 [InlineData("{\"schema\":1,\"masterVolume\":101,\"rooms\":[]}")]
 [InlineData("{\"schema\":\"1\",\"masterVolume\":25,\"rooms\":[]}")]
 [InlineData("{\"schema\":1,\"schema\":1,\"masterVolume\":25,\"rooms\":[]}")]
 [InlineData("{\"schema\":1,\"masterVolume\":25,\"rooms\":[],\"selected\":true}")]
 public async Task InvalidStateUsesDefaultsAndPreservesOriginalBeforeExplicitNewControls(string corrupt)
 {
  using var state=new State();Directory.CreateDirectory(state.Path);string path=Path.Combine(state.Path,"controls-v1.json");File.WriteAllText(path,corrupt,Encoding.UTF8);
  var controller=new ControlPreferencesController(new JsonControlPreferencesStore(state.Path));await controller.InitializeAsync();Assert.Equal(25,controller.MasterVolume);Assert.NotNull(controller.Notice);Assert.Equal(corrupt,File.ReadAllText(path));
  controller.SetMaster(30);await controller.FlushAsync();Assert.Null(controller.Notice);Assert.Equal(corrupt,File.ReadAllText(Directory.GetFiles(state.Path,"controls-invalid-*.json").Single()));
 }
 [Theory][InlineData(0)][InlineData(131073)]
 public async Task InvalidSizeDoesNotAbortInitializationAndExplicitSavePreservesOriginal(int length)
 {
  using var state=new State();Directory.CreateDirectory(state.Path);string path=Path.Combine(state.Path,"controls-v1.json");byte[] original=Enumerable.Repeat((byte)0x58,length).ToArray();File.WriteAllBytes(path,original);
  var controller=new ControlPreferencesController(new JsonControlPreferencesStore(state.Path));await controller.InitializeAsync();Assert.Equal(25,controller.MasterVolume);Assert.NotNull(controller.Notice);Assert.Equal(original,File.ReadAllBytes(path));
  controller.SetMaster(30);await controller.FlushAsync();Assert.Null(controller.Notice);Assert.Equal(original,File.ReadAllBytes(Directory.GetFiles(state.Path,"controls-invalid-*.json").Single()));
  var reloaded=new ControlPreferencesController(new JsonControlPreferencesStore(state.Path));await reloaded.InitializeAsync();Assert.Equal(30,reloaded.MasterVolume);Assert.Null(reloaded.Notice);
 }
 [Fact]public async Task ExactlyAtReadLimitValidStateIsAccepted()
 {
  using var state=new State();Directory.CreateDirectory(state.Path);string json="{\"schema\":1,\"masterVolume\":47,\"rooms\":[]}";File.WriteAllBytes(Path.Combine(state.Path,"controls-v1.json"),Encoding.UTF8.GetBytes(json.PadRight(131072)));
  var loaded=await new JsonControlPreferencesStore(state.Path).LoadAsync(default);Assert.Equal(47,loaded.Preferences.MasterVolume);Assert.Null(loaded.Notice);
 }
 [Fact]public async Task ExternalReplacementOfInvalidSizeStateIsNotMovedOrOverwritten()
 {
  using var state=new State();Directory.CreateDirectory(state.Path);string path=Path.Combine(state.Path,"controls-v1.json");File.WriteAllBytes(path,[]);var store=new JsonControlPreferencesStore(state.Path);await store.LoadAsync(default);
  string replacement="{\"schema\":1,\"masterVolume\":37,\"rooms\":[]}";File.WriteAllText(path,replacement);
  await Assert.ThrowsAsync<IOException>(()=>store.SaveAsync(ControlPreferences.Default,default));Assert.Equal(replacement,File.ReadAllText(path));Assert.Empty(Directory.GetFiles(state.Path,"controls-invalid-*.json"));
 }
 [Fact]public async Task ExternalStateChangeIsNotOverwrittenByAnOlderUiOwner()
 {
  using var state=new State();var store=new JsonControlPreferencesStore(state.Path);await store.LoadAsync(default);await store.SaveAsync(ControlPreferences.Default,default);
  string file=Path.Combine(state.Path,"controls-v1.json");string changed=File.ReadAllText(file).Replace("25","35",StringComparison.Ordinal);File.WriteAllText(file,changed);
  await Assert.ThrowsAsync<IOException>(()=>store.SaveAsync(new(50,ImmutableDictionary<string,RoomControlPreference>.Empty),default));Assert.Equal(changed,File.ReadAllText(file));
 }
 [Fact]public async Task RapidEditsKeepOneWriterAndTheLatestImmutableSnapshot()
 {
  var store=new BlockingStore();var controller=new ControlPreferencesController(store);await controller.InitializeAsync();controller.SetMaster(26);await store.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
  for(int value=0;value<=100;value++){controller.SetMaster(value);controller.SetRoom(Room,new(value,value*5));}
  Assert.Equal(1,store.Calls);store.Release.SetResult();await controller.FlushAsync().WaitAsync(TimeSpan.FromSeconds(3));
  Assert.InRange(store.Calls,1,2);Assert.Equal(100,store.Saved!.MasterVolume);Assert.Equal(new(100,500),store.Saved.For(Room));
 }
 private sealed class BlockingStore:IControlPreferencesStore
 {
  public TaskCompletionSource Entered{get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);public TaskCompletionSource Release{get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);public int Calls;public ControlPreferences? Saved;
  public Task<ControlPreferencesLoad> LoadAsync(CancellationToken token)=>Task.FromResult(new ControlPreferencesLoad(ControlPreferences.Default));
  public async Task SaveAsync(ControlPreferences preferences,CancellationToken token){Interlocked.Increment(ref Calls);Entered.TrySetResult();await Release.Task;Saved=preferences;}
 }
 private sealed class State:IDisposable
 {
  public string Path{get;}=System.IO.Path.Combine(AppContext.BaseDirectory,"synthetic-controls",Guid.NewGuid().ToString("N"));
  public void Dispose(){if(!System.IO.Path.GetFullPath(Path).StartsWith(System.IO.Path.GetFullPath(AppContext.BaseDirectory),StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException();if(Directory.Exists(Path))Directory.Delete(Path,true);}
 }
}
