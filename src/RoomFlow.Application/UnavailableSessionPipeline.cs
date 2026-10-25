using RoomFlow.Core;

namespace RoomFlow.Application;

// Production P01 composition: fail explicitly before any network/audio/routing activity.
public sealed class UnavailableSessionPipelineFactory : ISessionPipelineFactory
{
    public ISessionPipeline Create() => new UnavailableSessionPipeline();

    private sealed class UnavailableSessionPipeline : ISessionPipeline
    {
        public bool RoutingOwned => false;
        public Task PrepareAsync(SessionRequest request, CancellationToken cancellationToken) =>
            Task.FromException(new RoomFlowException(ErrorCode.EngineUnavailable,
                "Ljudmotorn är inte implementerad. Uppspelning är inte tillgänglig i denna version."));
        public Task StartAsync(CancellationToken cancellationToken) =>
            Task.FromException(new RoomFlowException(ErrorCode.EngineUnavailable, "Ljudmotorn är inte implementerad."));
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task RestoreAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
