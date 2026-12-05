using RoomFlow.Application;
namespace RoomFlow.Tests;
public sealed class BoundedShutdownTests
{
    [Fact] public async Task ABlockedBranchDoesNotSuppressIndependentCleanupOrClaimCompletion()
    {
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int restored = 0;
        var result = await BoundedShutdown.RunAsync([() => held.Task, () => { Interlocked.Increment(ref restored); return Task.CompletedTask; }], TimeSpan.FromMilliseconds(50));
        Assert.False(result.Completed); Assert.False(result.CleanupSucceeded); Assert.Equal(1, restored);
        held.SetResult();
    }
    [Fact] public async Task AFailedBranchStillRunsAllOtherCleanup()
    {
        int restored = 0;
        var result = await BoundedShutdown.RunAsync([() => Task.FromException(new IOException()), () => { restored++; return Task.CompletedTask; }], TimeSpan.FromSeconds(3));
        Assert.True(result.Completed); Assert.False(result.CleanupSucceeded); Assert.Equal(1, restored);
    }
}
