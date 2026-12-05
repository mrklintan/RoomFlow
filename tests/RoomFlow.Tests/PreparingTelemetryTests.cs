using RoomFlow.Application;
using RoomFlow.Core;
namespace RoomFlow.Tests;
public sealed class PreparingTelemetryTests
{
 [Fact]public async Task UiReadsDuringAwaitedPreparationNeverReadTheAdaptersMutableInventory()
 {
  var pipeline=new PreparingPipeline();var coordinator=new SessionCoordinator(pipeline);var id=new ReceiverId("synthetic");
  var start=coordinator.StartAsync(new SessionRequest([new(id,new(100,25))]));await pipeline.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
  for(int poll=0;poll<100;poll++)Assert.Null(coordinator.GetTelemetry(id));Assert.Equal(0,pipeline.Reads);
  pipeline.Release.SetResult();Assert.Equal(SessionStartResult.Started,await start);
  Assert.Equal(25,coordinator.GetTelemetry(id)!.Volume);Assert.Equal(1,pipeline.Reads);
  await coordinator.StopAsync();var retained=coordinator.GetTelemetry(id);Assert.NotNull(retained);Assert.False(retained.Active);Assert.Equal(100,retained.InputFrames);
 }
 private sealed class PreparingPipeline:ISessionPipeline,ISessionPipelineFactory,IReceiverStreamTelemetry
 {
  public TaskCompletionSource Entered {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);public TaskCompletionSource Release {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
  private bool _preparing,_active;public int Reads;public bool RoutingOwned {get;private set;}
  public ISessionPipeline Create()=>this;
  public async Task PrepareAsync(SessionRequest request,CancellationToken token){_preparing=true;Entered.SetResult();try{await Release.Task.WaitAsync(token);}finally{_preparing=false;}}
  public Task StartAsync(CancellationToken token){_active=true;RoutingOwned=true;return Task.CompletedTask;}
  public Task StopAsync(CancellationToken token){_active=false;return Task.CompletedTask;}
  public Task RestoreAsync(CancellationToken token){RoutingOwned=false;return Task.CompletedTask;}
  public ReceiverStreamTelemetry? GetTelemetry(ReceiverId receiver){if(_preparing)throw new InvalidOperationException("The mutable adapter inventory must not be read during preparation.");Reads++;return new(_active,25,0,true,100,50,1000,1,1,100,0);}
 }
}
