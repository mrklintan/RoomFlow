using RoomFlow.App;
using RoomFlow.Core;
using RoomFlow.WindowsAudio;
namespace RoomFlow.Tests;

// This compiles/executes the actual production GuardedRoutingSession source.
// Only synchronous platform/process/witness boundaries are fake; no native call.
public sealed class GuardedRoutingPreparationTests
{
    [Fact] public async Task BlockedWitnessCreationHonorsDeadlineAndLateWitnessIsDisposedWithoutLaunchingGuardian()
    {
        var platform=new Platform { BlockWitness=true };var routing=New(platform);using var stop=new CancellationTokenSource();
        Task prepare=routing.PrepareAsync(stop.Token);await platform.WitnessStarted.Task.WaitAsync(Budget);stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>prepare.WaitAsync(Budget));
        await Assert.ThrowsAsync<IOException>(()=>routing.DisposeAsync().AsTask().WaitAsync(Budget));Assert.True(routing.PreparationPending);
        platform.WitnessRelease.SetResult();await Settled(routing);
        Assert.Equal(1,platform.Witness.DisposeCount);Assert.Equal(0,platform.GuardianCreations);Assert.Equal(0,platform.Client.Prepares);
    }
    [Fact] public async Task BlockedOriginalGuardianCreationReturnsToCleanupAndCannotAcquireRoutingWhenItReturnsLate()
    {
        var platform=new Platform();platform.Process.BlockStart=true;var routing=New(platform);using var stop=new CancellationTokenSource();
        Task prepare=routing.PrepareAsync(stop.Token);await platform.Process.Started.Task.WaitAsync(Budget);stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>prepare.WaitAsync(Budget));
        await Assert.ThrowsAsync<IOException>(()=>routing.DisposeAsync().AsTask().WaitAsync(Budget));Assert.True(routing.PreparationPending);
        Assert.True(platform.Process.StopRequested);platform.Process.Release.SetResult();await Settled(routing);
        Assert.Equal(1,platform.Process.Starts);Assert.Equal(0,platform.Process.Marks);Assert.Equal(0,platform.Client.Prepares);
        Assert.True(routing.GuardianObservation.Exited);Assert.Equal(1,platform.Witness.DisposeCount);
    }
    [Fact] public async Task DisposeIntentCancelsTheActualPrepareWaitEvenWithoutCallerCancellation()
    {
        var platform=new Platform { BlockWitness=true };var routing=New(platform);
        Task prepare=routing.PrepareAsync(default);await platform.WitnessStarted.Task.WaitAsync(Budget);
        Task dispose=routing.DisposeAsync().AsTask();await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>prepare.WaitAsync(Budget));
        await Assert.ThrowsAsync<IOException>(()=>dispose.WaitAsync(Budget));platform.WitnessRelease.SetResult();await Settled(routing);
        Assert.Equal(0,platform.GuardianCreations);Assert.Equal(0,platform.Client.Prepares);
    }
    [Fact] public async Task LateConnectionIsDisposedAndNeverPermitsPrepareAfterDeadline()
    {
        var platform=new Platform { BlockConnect=true };var routing=New(platform);using var stop=new CancellationTokenSource();
        Task prepare=routing.PrepareAsync(stop.Token);await platform.ConnectStarted.Task.WaitAsync(Budget);stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>prepare.WaitAsync(Budget));
        await Assert.ThrowsAsync<IOException>(()=>routing.DisposeAsync().AsTask().WaitAsync(Budget));
        platform.ConnectRelease.SetResult();await Settled(routing);
        Assert.Equal(1,platform.Client.Disposes);Assert.Equal(0,platform.Process.Marks);Assert.Equal(0,platform.Client.Prepares);
    }
    [Fact] public async Task BlockedArmHonorsDeadlineAndLateArmCannotCommitOrRaceWitnessDisposal()
    {
        var platform=new Platform();platform.Witness.BlockArm=true;var routing=New(platform);var lease=await routing.PrepareAsync(default);
        using var stop=new CancellationTokenSource();Task commit=routing.CommitAsync(lease,stop.Token);await platform.Witness.ArmStarted.Task.WaitAsync(Budget);stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>commit.WaitAsync(Budget));
        await Assert.ThrowsAsync<IOException>(()=>routing.DisposeAsync().AsTask().WaitAsync(Budget));
        Assert.Equal(0,platform.Witness.DisposeCount);Assert.True(platform.Process.MayOwn);Assert.Equal(0,platform.Client.Commits);
        platform.Witness.ArmRelease.SetResult();await Settled(routing);
        Assert.Equal(1,platform.Client.Prepares);Assert.Equal(0,platform.Client.Commits);Assert.Equal(1,platform.Witness.DisposeCount);Assert.False(platform.Witness.ConcurrentDispose);
    }
    [Fact] public async Task NormalCompositionKeepsOriginalLifetimeAndRestoresBeforeConfirmedDisposal()
    {
        var platform=new Platform();var routing=New(platform);var lease=await routing.PrepareAsync(default);
        await routing.CommitAsync(lease,default);Assert.Same(platform.Process.Lifetime,platform.Witness.ArmedLifetime);
        await routing.RestoreAsync(lease,default);await routing.DisposeAsync();
        Assert.False(routing.PreparationPending);Assert.Equal(1,platform.Process.Starts);Assert.Equal(1,platform.Process.Marks);
        Assert.Equal(1,platform.Client.Prepares);Assert.Equal(1,platform.Client.Commits);Assert.Equal(1,platform.Client.Restores);Assert.Equal(1,platform.Witness.DisposeCount);
        await Assert.ThrowsAnyAsync<Exception>(()=>routing.PrepareAsync(default));Assert.Equal(1,platform.Process.Starts);
    }
    [Fact]public async Task ActualWitnessPreparationFaultRetainsItsStageAndSafeInnerCause()
    {
        var platform=new Platform{WitnessError=new System.Runtime.InteropServices.COMException("PRIVATE PIN9988",unchecked((int)0x80040154))};var routing=New(platform);
        var error=await Assert.ThrowsAsync<RoomFlowException>(()=>routing.PrepareAsync(default));Assert.Equal(PreparationStage.MuteWitness,error.Preparation?.Stage);Assert.Contains(error.Preparation!.Causes,cause=>cause.Kind==PreparationCauseKind.Com&&cause.Code==PreparationErrorCode.ClassNotRegistered);Assert.Equal(0,platform.GuardianCreations);await routing.DisposeAsync();
    }
    private static readonly TimeSpan Budget=TimeSpan.FromSeconds(3);
    private static GuardedRoutingSession New(Platform platform)=>new(platform,TimeSpan.FromMilliseconds(20));
    private static async Task Settled(GuardedRoutingSession session){using var timeout=new CancellationTokenSource(Budget);while(session.PreparationPending)await Task.Delay(5,timeout.Token);await session.DisposeAsync().AsTask().WaitAsync(Budget);}
    private static TaskCompletionSource Signal()=>new(TaskCreationOptions.RunContinuationsAsynchronously);
    private sealed class Lifetime:IGuardianLifetime
    {public TaskCompletionSource End {get;}=Signal();public Task Ended=>End.Task;}
    private sealed class Process:IGuardedRoutingProcess
    {
        public readonly Lifetime Lifetime=new();public readonly TaskCompletionSource Started=Signal(),Release=Signal();
        public bool BlockStart,MayOwn;public volatile bool StopRequested;private volatile bool _startFinished;public int Starts,Marks;
        public void Start(){Starts++;Started.TrySetResult();if(BlockStart)Release.Task.GetAwaiter().GetResult();_startFinished=true;}
        public bool CreationPending=>Starts!=0&&!_startFinished;
        public IGuardianLifetime RetainLifetime()=>Lifetime;
        public void MarkRoutingOwnershipPossible(){if(StopRequested)throw new InvalidOperationException();MayOwn=true;Marks++;}
        public Task StopAsync(){StopRequested=true;if(CreationPending)return Task.FromException(new IOException("Synthetic original creation pending."));Lifetime.End.TrySetResult();return Task.CompletedTask;}
        public OriginalGuardianObservation Observation=>new(Starts!=0,100,123,Lifetime.Ended.IsCompletedSuccessfully,Lifetime.Ended.IsCompletedSuccessfully?0u:null);
    }
    private sealed class Witness:IGuardedRoutingWitness
    {
        public readonly TaskCompletionSource ArmStarted=Signal(),ArmRelease=Signal();public bool BlockArm,ConcurrentDispose;private volatile bool _arming;public int DisposeCount;public IGuardianLifetime? ArmedLifetime;
        public void Arm(RoutingLease lease,IGuardianLifetime guardian){_arming=true;ArmStarted.TrySetResult();if(BlockArm)ArmRelease.Task.GetAwaiter().GetResult();ArmedLifetime=guardian;_arming=false;}
        public Task RestoreAsync(RoutingLease lease)=>Task.CompletedTask;
        public ValueTask DisposeAsync(){ConcurrentDispose|=_arming;DisposeCount++;return ValueTask.CompletedTask;}
    }
    private sealed class Client(Process process):IAudioRouting,IAsyncDisposable
    {
        private readonly RoutingLease _lease=new(Guid.NewGuid(),WindowsEndpointMuteRouting.CaptureEndpoint);public int Prepares,Commits,Restores,Disposes;
        public Task<RoutingLease> PrepareAsync(CancellationToken token){Prepares++;return Task.FromResult(_lease);}
        public Task CommitAsync(RoutingLease lease,CancellationToken token){Commits++;return Task.CompletedTask;}
        public Task RestoreAsync(RoutingLease lease,CancellationToken token){Restores++;return Task.CompletedTask;}
        public Task RecoverAsync(CancellationToken token)=>throw new InvalidOperationException();
        public ValueTask DisposeAsync(){if(Disposes==0){Disposes++;process.Lifetime.End.TrySetResult();}return ValueTask.CompletedTask;}
    }
    private sealed class Platform:IGuardedRoutingPlatform
    {
        public readonly Process Process=new();public readonly Witness Witness=new();public readonly Client Client;
        public readonly TaskCompletionSource WitnessStarted=Signal(),WitnessRelease=Signal(),ConnectStarted=Signal(),ConnectRelease=Signal();
        public bool BlockWitness,BlockConnect;public Exception? WitnessError;public int GuardianCreations;public Platform()=>Client=new(Process);
        public bool HostStopping=>false;public Task EnsureHostAsync(CancellationToken token)=>Task.CompletedTask;public Task StopHostAsync()=>Task.CompletedTask;
        public IGuardedRoutingWitness CreateWitness(){if(WitnessError is {} error)throw error;WitnessStarted.TrySetResult();if(BlockWitness)WitnessRelease.Task.GetAwaiter().GetResult();return Witness;}
        public IGuardedRoutingProcess CreateGuardian(){GuardianCreations++;return Process;}
        public async Task<IAudioRouting> ConnectAsync(IGuardedRoutingProcess process,IGuardianLifetime lifetime,CancellationToken token){ConnectStarted.TrySetResult();if(BlockConnect)await ConnectRelease.Task;return Client;}
    }
}
