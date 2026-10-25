using RoomFlow.Application;
using RoomFlow.Core;

namespace RoomFlow.Tests;

[Trait("Requirement", "DELAY-01")]
[Trait("Evidence", "AutomatedContract")]
public sealed class ReceiverDelayTests
{
    [Fact]
    public void EveryFiveMillisecondStepIsAccepted()
    {
        for (int value = 0; value <= 1000; value += 5)
            Assert.Equal(value, new ReceiverDelay(value).Milliseconds);
    }

    [Theory]
    [InlineData(-5)]
    [InlineData(-1)]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(999)]
    [InlineData(1001)]
    [InlineData(1005)]
    [InlineData(int.MaxValue)]
    public void InvalidDelayIsRejectedWithoutRounding(int value) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new ReceiverDelay(value));

    [Fact]
    public void DecreasingRequestedDelayDoesNotInventAppliedValue()
    {
        var receiver = new ReceiverId("test-only:logical-stereo-pair");
        var state = new DelayState(receiver, new(200), new(400), DelayTransitionState.Applying);
        Assert.True(state.IsPending);
        Assert.Equal(400, state.Applied!.Milliseconds);
        Assert.False((state with { Applied = new(200), Transition = DelayTransitionState.Applied }).IsPending);
        Assert.True(new DelayState(receiver, new(0), null, DelayTransitionState.NotApplied).IsPending);
        var failed = state with { Transition = DelayTransitionState.Failed,
            Error = new(ErrorCode.LiveDelayUnsupported, "Test-only unsupported delay.") };
        Assert.Equal(receiver, failed.Receiver);
        Assert.Equal(400, failed.Applied!.Milliseconds);
        Assert.NotNull(failed.Error);
    }

    [Fact]
    [Trait("Evidence", "TestDoubleOnly")]
    public async Task UnimplementedLiveChangeNeverRestartsOrStopsAudio()
    {
        var fake = new TestSessionPipeline();
        var coordinator = new SessionCoordinator(fake);
        var receiver = new ReceiverId("test-only:logical-stereo-pair");
        await coordinator.StartAsync(new([new(receiver, new(20, 50))]));
        var error = await Assert.ThrowsAsync<RoomFlowException>(() => coordinator.SetReceiverDelayAsync(receiver, new(500)));
        Assert.Equal(ErrorCode.LiveDelayUnsupported, error.Code);
        Assert.Equal(["prepare", "start"], fake.Calls);
        Assert.Equal(SessionPhase.Streaming, coordinator.Snapshot.Phase);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => coordinator.SetReceiverDelayAsync(receiver, new(0), new(true)));
        Assert.Equal(["prepare", "start"], fake.Calls);
        await coordinator.CloseAsync();
    }
}
