using RoomFlow.Core;
namespace RoomFlow.Application;

// One explicit user intent owns authorization and the following audio Start.
// Stop/Exit cancels pending authorization and prevents continuation after a PIN.
public sealed class ExplicitSessionStart(IReceiverCatalog catalog, IReceiverAuthorization? authorization, ISessionCoordinator coordinator)
{
    public bool CoordinatorRequested { get; private set; }
    public SessionError? PreparationFailure { get; private set; }
    public async Task<SessionStartResult> RunAsync(SessionRequest request, Func<bool> intentCurrent, Func<Task> beforeAudioStart, CancellationToken token)
    {
        CoordinatorRequested=false;PreparationFailure=null;
        var checkpoint=PreparationCheckpoint.BeforeAuthorization;
        try
        {
            request = request.CaptureTargets(catalog);
            checkpoint=PreparationCheckpoint.DuringAuthorization;
            if(authorization is not null)await authorization.EnsureForStartAsync(request,token);
            token.ThrowIfCancellationRequested();
            if(!intentCurrent())throw new OperationCanceledException("The explicit Start was cancelled.",token);
            checkpoint=PreparationCheckpoint.BeforeCoordinatorStart;
            await beforeAudioStart();
            token.ThrowIfCancellationRequested();
            if(!intentCurrent())throw new OperationCanceledException("The explicit Start was cancelled.",token);
            CoordinatorRequested=true;
            return await coordinator.StartAsync(request,token);
        }
        catch(RoomFlowException error) when(!CoordinatorRequested)
        {
            var stage=error.PreparationCheckpoint==PreparationCheckpoint.Unknown?checkpoint:error.PreparationCheckpoint;
            var change=error.Code==ErrorCode.UnsupportedReceiver && error.TargetChange==ReceiverTargetChange.None?ReceiverTargetChange.UnavailableOrOverlapping:error.TargetChange;
            var detail=PreparationFailures.Wrap(error,stage==PreparationCheckpoint.DuringAuthorization?PreparationStage.ReceiverAuthentication:PreparationStage.Catalog);
            PreparationFailure=new(error.Code,error.Message,stage,change,detail.Preparation);
            throw new RoomFlowException(error.Code,detail.Message,error){PreparationCheckpoint=stage,TargetChange=change,Preparation=detail.Preparation};
        }
        catch(Exception error) when(!CoordinatorRequested && (error is not OperationCanceledException || !token.IsCancellationRequested && intentCurrent()))
        {
            var detail=PreparationFailures.Wrap(error,checkpoint==PreparationCheckpoint.DuringAuthorization?PreparationStage.ReceiverAuthentication:PreparationStage.Catalog);
            PreparationFailure=new(detail.Code,detail.Message,checkpoint,detail.TargetChange,detail.Preparation);
            throw detail;
        }
    }
}
