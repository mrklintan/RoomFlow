using RoomFlow.Application;
using RoomFlow.Core;

namespace RoomFlow.Tests;

[Trait("Requirement", "LIFE-04")]
[Trait("Evidence", "TestDoubleOnly")]
public sealed class SessionCoordinatorTests
{
    private static SessionRequest Selection => new([new(new("test-only:receiver"), new(20, 50))]);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Fact]
    [Trait("Requirement", "LIFE-03")]
    public async Task ConstructionAndIdleCloseHaveNoSessionSideEffects()
    {
        var fake = new TestSessionPipeline();
        var coordinator = new SessionCoordinator(fake);
        Assert.Equal(SessionPhase.Idle, coordinator.Snapshot.Phase);
        Assert.Empty(coordinator.Snapshot.Selected);
        await coordinator.CloseAsync().WaitAsync(Timeout);
        Assert.Equal(0, fake.CreateCount);
        Assert.Empty(fake.Calls);
        Assert.True(coordinator.Snapshot.IsClosed);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => coordinator.StartAsync(Selection));
    }

    [Fact]
    public async Task ConcurrentStartsProduceOneSessionAndConfirmOnlyAfterPreparation()
    {
        var fake = new TestSessionPipeline { HoldPrepare = true };
        var coordinator = new SessionCoordinator(fake);
        int requested = 0;
        var allRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var starts = Enumerable.Range(0, 20).Select(_ => Task.Run(() =>
        {
            var task = coordinator.StartAsync(Selection);
            if (Interlocked.Increment(ref requested) == 20) allRequested.SetResult();
            return task;
        })).ToArray();
        await fake.EnteredPrepare.Task.WaitAsync(Timeout);
        await allRequested.Task.WaitAsync(Timeout);
        Assert.Empty(coordinator.Snapshot.Active);
        Assert.Equal(SessionPhase.Preparing, coordinator.Snapshot.Phase);
        fake.ContinuePrepare.SetResult();
        await Task.WhenAll(starts).WaitAsync(Timeout);
        Assert.All(starts, task => Assert.Equal(SessionStartResult.Started, task.Result));
        Assert.Equal(1, fake.CreateCount);
        Assert.Equal(["prepare", "start"], fake.Calls);
        Assert.Single(coordinator.Snapshot.Active);
        Assert.Equal(SessionStartResult.AlreadyStreaming, await coordinator.StartAsync(Selection));
        await coordinator.StopAsync().WaitAsync(Timeout);
        Assert.Equal(["prepare", "start", "stop", "restore"], fake.Calls);
        Assert.False(fake.ConcurrentCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StopAndCloseCancelPreparationBeforeCleanup(bool close)
    {
        var fake = new TestSessionPipeline { HoldPrepare = true };
        var coordinator = new SessionCoordinator(fake);
        var start = coordinator.StartAsync(Selection);
        await fake.EnteredPrepare.Task.WaitAsync(Timeout);
        await (close ? coordinator.CloseAsync() : coordinator.StopAsync()).WaitAsync(Timeout);
        Assert.Equal(SessionStartResult.Cancelled, await start);
        Assert.Equal(["prepare", "stop", "restore"], fake.Calls);
        Assert.False(fake.ConcurrentCalls);
        Assert.False(fake.CleanupReceivedCancellation);
        Assert.False(coordinator.Snapshot.RoutingOwned);
        Assert.Empty(coordinator.Snapshot.Active);
        Assert.Equal(close ? SessionPhase.Closed : SessionPhase.Ready, coordinator.Snapshot.Phase);
    }

    [Fact]
    public async Task CallerCancellationRollsBackPartialPreparation()
    {
        var fake = new TestSessionPipeline { HoldPrepare = true };
        var coordinator = new SessionCoordinator(fake);
        using var cancel = new CancellationTokenSource();
        var start = coordinator.StartAsync(Selection, cancel.Token);
        await fake.EnteredPrepare.Task.WaitAsync(Timeout);
        await cancel.CancelAsync();
        Assert.Equal(SessionStartResult.Cancelled, await start.WaitAsync(Timeout));
        Assert.Equal(["prepare", "stop", "restore"], fake.Calls);
        Assert.Equal(SessionPhase.Ready, coordinator.Snapshot.Phase);
    }

    [Fact]
    public async Task StopCallerCancellationDoesNotAbandonCleanupAndCloseIsTerminal()
    {
        var fake = new TestSessionPipeline { HoldStop = true };
        var coordinator = new SessionCoordinator(fake);
        await coordinator.StartAsync(Selection).WaitAsync(Timeout);
        using var cancel = new CancellationTokenSource();
        var stop = coordinator.StopAsync(cancel.Token);
        await fake.EnteredStop.Task.WaitAsync(Timeout);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stop);
        await Assert.ThrowsAsync<InvalidOperationException>(() => coordinator.StartAsync(Selection));
        var close = coordinator.CloseAsync();
        fake.ContinueStop.SetResult();
        await close.WaitAsync(Timeout);
        Assert.Equal(["prepare", "start", "stop", "restore"], fake.Calls);
        Assert.Equal(SessionPhase.Closed, coordinator.Snapshot.Phase);
        Assert.False(fake.ConcurrentCalls);
        Assert.False(fake.CleanupReceivedCancellation);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => coordinator.StartAsync(Selection));
    }

    [Fact]
    public async Task FailedPreparationRestoresAndNeverRetriesAutomatically()
    {
        var fake = new TestSessionPipeline { FailPrepare = true };
        var coordinator = new SessionCoordinator(fake);
        Assert.Equal(SessionStartResult.Failed, await coordinator.StartAsync(Selection).WaitAsync(Timeout));
        Assert.Equal(["prepare", "stop", "restore"], fake.Calls);
        Assert.Equal(ErrorCode.RoutingFailed, Assert.Single(coordinator.Snapshot.Errors).Code);
        Assert.False(coordinator.Snapshot.RoutingOwned);
        Assert.Equal(1, fake.CreateCount);
    }

    [Fact]
    public async Task StartFailureDoesNotExposeRawExceptionText()
    {
        var fake = new TestSessionPipeline { FailStart = true };
        var coordinator = new SessionCoordinator(fake);
        Assert.Equal(SessionStartResult.Failed, await coordinator.StartAsync(Selection).WaitAsync(Timeout));
        Assert.Equal(["prepare", "start", "stop", "restore"], fake.Calls);
        Assert.DoesNotContain("Secret", Assert.Single(coordinator.Snapshot.Errors).Message);
    }

    [Fact]
    public async Task StopFailureStillRestoresAndRequiresExplicitCleanupRetry()
    {
        var fake = new TestSessionPipeline { FailStop = true };
        var coordinator = new SessionCoordinator(fake);
        await coordinator.StartAsync(Selection).WaitAsync(Timeout);
        await coordinator.StopAsync().WaitAsync(Timeout);
        Assert.Equal(["prepare", "start", "stop", "restore"], fake.Calls);
        Assert.False(coordinator.Snapshot.RoutingOwned);
        Assert.Equal(SessionPhase.Faulted, coordinator.Snapshot.Phase);
        await Assert.ThrowsAsync<InvalidOperationException>(() => coordinator.StartAsync(Selection));
        fake.FailStop = false;
        await coordinator.StopAsync().WaitAsync(Timeout);
        Assert.Equal(SessionPhase.Ready, coordinator.Snapshot.Phase);
        Assert.Equal(1, fake.CreateCount);
    }

    [Fact]
    public async Task RestoreFailureRetainsOwnershipAndCanBeRetriedAfterClose()
    {
        var fake = new TestSessionPipeline { FailRestore = true };
        var coordinator = new SessionCoordinator(fake);
        await coordinator.StartAsync(Selection).WaitAsync(Timeout);
        await coordinator.CloseAsync().WaitAsync(Timeout);
        Assert.True(coordinator.Snapshot.RoutingOwned);
        Assert.Equal(ErrorCode.RestoreFailed, Assert.Single(coordinator.Snapshot.Errors).Code);
        Assert.True(coordinator.Snapshot.IsClosed);
        fake.FailRestore = false;
        await coordinator.CloseAsync().WaitAsync(Timeout);
        Assert.False(coordinator.Snapshot.RoutingOwned);
        Assert.Equal(SessionPhase.Closed, coordinator.Snapshot.Phase);
    }

    [Fact]
    public async Task PreCancelledCloseStillCleansUp()
    {
        var fake = new TestSessionPipeline { HoldStop = true };
        var coordinator = new SessionCoordinator(fake);
        await coordinator.StartAsync(Selection).WaitAsync(Timeout);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => coordinator.CloseAsync(new(true)));
        await fake.EnteredStop.Task.WaitAsync(Timeout);
        var completion = coordinator.CloseAsync();
        fake.ContinueStop.SetResult();
        await completion.WaitAsync(Timeout);
        Assert.False(coordinator.Snapshot.RoutingOwned);
        Assert.Equal(SessionPhase.Closed, coordinator.Snapshot.Phase);
    }

    [Fact]
    public void DuplicateAndEmptySelectionsAreRejected()
    {
        Assert.Throws<ArgumentException>(() => new SessionRequest([]));
        Assert.Throws<ArgumentException>(() => new SessionRequest([Selection.Receivers[0], Selection.Receivers[0]]));
    }
}
