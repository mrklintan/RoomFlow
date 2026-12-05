using RoomFlow.Core;
using RoomFlow.WindowsAudio;

namespace RoomFlow.Tests;

public sealed class RoutingGuardianTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task LossOfAnyRequiredOwnerRestoresAndRejectsFurtherChanges(int owner)
    {
        var routing = new Routing();
        var lives = new[] { new Lifetime(), new Lifetime(), new Lifetime() };
        var guardian = new RoutingGuardian(routing, lives);
        Task run = guardian.RunAsync(default);
        RoutingLease lease = await guardian.PrepareAsync(default);
        await guardian.CommitAsync(lease, default);
        lives[owner].Lose();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, routing.Restores);
        Assert.False(routing.Changed);
        await Assert.ThrowsAsync<RoomFlowException>(() => guardian.CommitAsync(lease, default));
    }

    [Fact]
    public async Task UiDeathDuringPrepareStillRetainsReturnedLeaseForRollback()
    {
        var routing = new Routing { HoldPrepare = true };
        var ui = new Lifetime();
        var guardian = new RoutingGuardian(routing, ui, new Lifetime(), new Lifetime());
        Task run = guardian.RunAsync(default);
        Task<RoutingLease> prepare = guardian.PrepareAsync(default);
        await routing.Preparing.Task.WaitAsync(TimeSpan.FromSeconds(5));
        ui.Lose();
        routing.AllowPrepare.TrySetResult();
        _ = await prepare.WaitAsync(TimeSpan.FromSeconds(5));
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, routing.Restores);
        Assert.Equal(0, routing.Commits);
    }

    [Fact]
    public async Task EngineDeathDuringPartialCommitWaitsForCommitBeforeRollback()
    {
        var routing = new Routing { HoldCommit = true };
        var engine = new Lifetime();
        var guardian = new RoutingGuardian(routing, new Lifetime(), engine, new Lifetime());
        Task run = guardian.RunAsync(default);
        RoutingLease lease = await guardian.PrepareAsync(default);
        Task commit = guardian.CommitAsync(lease, default);
        await routing.Committing.Task.WaitAsync(TimeSpan.FromSeconds(5));
        engine.Lose();
        Assert.Equal(0, routing.Restores);
        routing.AllowCommit.TrySetResult();
        await commit.WaitAsync(TimeSpan.FromSeconds(5));
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, routing.Restores);
        Assert.False(routing.Changed);
    }

    [Fact]
    public async Task FailedRollbackIsReportedRatherThanClaimingSuccessfulGuardianExit()
    {
        var routing = new Routing { FailRestore = true };
        var ui = new Lifetime();
        var guardian = new RoutingGuardian(routing, ui, new Lifetime(), new Lifetime());
        Task run = guardian.RunAsync(default);
        var lease = await guardian.PrepareAsync(default);
        await guardian.CommitAsync(lease, default);
        ui.Lose();
        var error = await Assert.ThrowsAsync<RoomFlowException>(() => run.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(ErrorCode.RestoreFailed, error.Code);
        Assert.True(routing.Changed);
    }

    [Fact]
    public async Task ExplicitStopDoesNotRestoreAgainWhenTheUiLaterExits()
    {
        var routing = new Routing();
        var ui = new Lifetime();
        var guardian = new RoutingGuardian(routing, ui, new Lifetime(), new Lifetime());
        Task run = guardian.RunAsync(default);
        var lease = await guardian.PrepareAsync(default);
        await guardian.CommitAsync(lease, default);
        await guardian.RestoreAsync(lease, default);
        ui.Lose();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, routing.Restores);
    }

    [Fact]
    public async Task BackendCoverageFailureRestoresEvenThoughUiEngineAndPipeAreStillAlive()
    {
        var routing = new Routing();
        var guardian = new RoutingGuardian(routing, new Lifetime(), new Lifetime(), new Lifetime());
        Task run = guardian.RunAsync(default);
        var lease = await guardian.PrepareAsync(default); await guardian.CommitAsync(lease, default);
        routing.FailCoverage();
        var error = await Assert.ThrowsAsync<RoomFlowException>(() => run.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(ErrorCode.RoutingFailed, error.Code); Assert.Equal(1, routing.Restores); Assert.False(routing.Changed);
    }

    private sealed class Lifetime : IGuardianLifetime
    {
        private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Ended => _ended.Task;
        public void Lose() => _ended.TrySetResult();
    }
    private sealed class Routing : IAudioRouting, IAudioRoutingLifetime
    {
        private readonly RoutingLease _lease = new(Guid.NewGuid(), "owned-capture");
        public bool HoldPrepare { get; init; }
        public bool HoldCommit { get; init; }
        public bool FailRestore { get; init; }
        public bool Changed { get; private set; }
        public int Restores { get; private set; }
        public int Commits { get; private set; }
        private readonly TaskCompletionSource _failure = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Failure => _failure.Task;
        public void FailCoverage() => _failure.TrySetException(new IOException("Synthetic endpoint coverage loss."));
        public TaskCompletionSource Preparing { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Committing { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource AllowPrepare { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource AllowCommit { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<RoutingLease> PrepareAsync(CancellationToken cancellationToken)
        {
            Preparing.TrySetResult();
            if (HoldPrepare) await AllowPrepare.Task; // Models a backend returning after cancellation.
            return _lease;
        }
        public async Task CommitAsync(RoutingLease lease, CancellationToken cancellationToken)
        {
            Commits++;
            Changed = true;
            Committing.TrySetResult();
            if (HoldCommit) await AllowCommit.Task;
        }
        public Task RestoreAsync(RoutingLease lease, CancellationToken cancellationToken)
        {
            Restores++;
            if (FailRestore) throw new IOException("Synthetic persistent restoration failure.");
            Changed = false;
            return Task.CompletedTask;
        }
        public Task RecoverAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
