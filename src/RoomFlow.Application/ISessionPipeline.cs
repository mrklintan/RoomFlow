using RoomFlow.Core;

namespace RoomFlow.Application;

// One pipeline per user-started session. Future adapters own audio transport and routing.
// Calls are serialized by SessionCoordinator; cleanup must be idempotent, including after
// partial Prepare/Start failure. Restore must check transaction ownership before writing.
public interface ISessionPipeline
{
    bool RoutingOwned { get; }
    Task PrepareAsync(SessionRequest request, CancellationToken cancellationToken);
    Task StartAsync(CancellationToken cancellationToken);
    Task StopAsync(CancellationToken cancellationToken);
    Task RestoreAsync(CancellationToken cancellationToken);
}

public interface ISessionPipelineFactory
{
    ISessionPipeline Create();
    ISessionPipeline Create(SessionRequest request) => Create();
}
