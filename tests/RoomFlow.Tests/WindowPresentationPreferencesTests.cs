using RoomFlow.Application;
namespace RoomFlow.Tests;
public sealed class WindowPresentationPreferencesTests
{
 [Theory][InlineData(false)][InlineData(true)]public async Task NormalAndMaximizedRoundTripWithNoSelectionOrAudioState(bool maximized)
 {
  using var state=new State();var controller=new WindowPresentationPreferences(new JsonWindowPresentationStore(state.Path));await controller.InitializeAsync();Assert.False(controller.Maximized);controller.RecordVisibleMode(!maximized);controller.RecordVisibleMode(maximized);await controller.FlushAsync();
  var next=new WindowPresentationPreferences(new JsonWindowPresentationStore(state.Path));await next.InitializeAsync();Assert.Equal(maximized,next.Maximized);Assert.Null(next.Notice);string json=File.ReadAllText(System.IO.Path.Combine(state.Path,"window-mode-v1.json"));Assert.DoesNotContain("selected",json);Assert.DoesNotContain("Minimized",json);Assert.Empty(Directory.GetFiles(state.Path,"*.writing"));
 }
 [Theory][InlineData(0)][InlineData(1025)]public async Task InvalidStateDoesNotBlockStartupOrOverwriteOriginal(int length)
 {
  using var state=new State();Directory.CreateDirectory(state.Path);string file=System.IO.Path.Combine(state.Path,"window-mode-v1.json");byte[] original=Enumerable.Repeat((byte)'x',length).ToArray();File.WriteAllBytes(file,original);var controller=new WindowPresentationPreferences(new JsonWindowPresentationStore(state.Path));await controller.InitializeAsync();Assert.False(controller.Maximized);Assert.NotNull(controller.Notice);controller.RecordVisibleMode(true);await controller.FlushAsync();Assert.Equal(original,File.ReadAllBytes(file));Assert.True(controller.Maximized);
 }
 [Fact]public async Task ExternalStateChangesArePreservedAndSaveFailureDoesNotChangeCurrentVisibleMode()
 {
  using var state=new State();var controller=new WindowPresentationPreferences(new JsonWindowPresentationStore(state.Path));await controller.InitializeAsync();controller.RecordVisibleMode(true);await controller.FlushAsync();string file=System.IO.Path.Combine(state.Path,"window-mode-v1.json");File.WriteAllText(file,"{\"schema\":1,\"maximized\":true,\"external\":1}");string changed=File.ReadAllText(file);controller.RecordVisibleMode(false);await controller.FlushAsync();Assert.False(controller.Maximized);Assert.NotNull(controller.Notice);Assert.Equal(changed,File.ReadAllText(file));
 }
 [Fact]public async Task LateLoadCannotOverrideVisibleModeAndHungSaveHasBoundedWait()
 {
  var store=new Delayed();var controller=new WindowPresentationPreferences(store,TimeSpan.FromMilliseconds(30));await controller.InitializeAsync().WaitAsync(TimeSpan.FromSeconds(1));Assert.NotNull(controller.Notice);controller.RecordVisibleMode(true);store.Read.SetResult(false);await Task.Yield();Assert.True(controller.Maximized);Assert.Equal(0,store.Writes);
  var saving=new Delayed();saving.Read.SetResult(false);var mode=new WindowPresentationPreferences(saving,TimeSpan.FromMilliseconds(30));await mode.InitializeAsync();mode.RecordVisibleMode(true);await mode.FlushAsync().WaitAsync(TimeSpan.FromSeconds(1));Assert.True(mode.Maximized);Assert.NotNull(mode.Notice);saving.Write.SetResult();
 }
 [Fact]public void ActualWindowWiringRestoresBeforeShowAndNeverRecordsMinimized()
 {
  string code=File.ReadAllText(System.IO.Path.Combine(AppContext.BaseDirectory,"ProductionMainWindowCode.txt"));Assert.Contains("WindowState=RestoredWindowState",code);Assert.Contains("WindowState is WindowState.Normal or WindowState.Maximized",code);Assert.Contains("_presentation.RecordVisibleMode(WindowState==WindowState.Maximized)",code);Assert.DoesNotContain("WindowState = WindowState.Normal;",code);Assert.Contains("WindowState = RestoredWindowState;\n        Show();",code.Replace("\r\n","\n"));
  string startup=File.ReadAllText(System.IO.Path.Combine(AppContext.BaseDirectory,"ProductionStartupCode.txt"));Assert.Contains("await windowPresentation.InitializeAsync()",startup);Assert.Contains("windowPresentation),windowPresentation,_themes,settings)",startup);
 }
 private sealed class Delayed:IWindowPresentationStore
 {public TaskCompletionSource<bool> Read{get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);public TaskCompletionSource Write{get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);public int Writes;public Task<bool> LoadAsync()=>Read.Task;public Task SaveAsync(bool mode){Writes++;return Write.Task;}}
 private sealed class State:IDisposable
 {public string Path{get;}=System.IO.Path.Combine(AppContext.BaseDirectory,"synthetic-window-mode",Guid.NewGuid().ToString("N"));public void Dispose(){if(!System.IO.Path.GetFullPath(Path).StartsWith(System.IO.Path.GetFullPath(AppContext.BaseDirectory),StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException();if(Directory.Exists(Path))Directory.Delete(Path,true);}}
}
