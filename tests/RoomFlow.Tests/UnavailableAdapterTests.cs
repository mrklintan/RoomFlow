using RoomFlow.AirPlay;
using RoomFlow.Application;
using RoomFlow.Core;
using RoomFlow.WindowsAudio;

namespace RoomFlow.Tests;

[Trait("Requirement", "LIFE-03")]
[Trait("Evidence", "AutomatedContract")]
public sealed class UnavailableAdapterTests
{
    [Fact]
    public async Task ProductionPipelineCannotClaimStreaming()
    {
        var coordinator = new SessionCoordinator(new UnavailableSessionPipelineFactory());
        var result = await coordinator.StartAsync(new([new(new("test-only:receiver"), new(20, 50))]));
        Assert.Equal(SessionStartResult.Failed, result);
        Assert.Equal(ErrorCode.EngineUnavailable, Assert.Single(coordinator.Snapshot.Errors).Code);
        Assert.Empty(coordinator.Snapshot.Active);
        Assert.False(coordinator.Snapshot.RoutingOwned);
        await coordinator.CloseAsync();
    }

    [Fact]
    public async Task DiscoveryDoesNotEmitInventedReceivers()
    {
        await using var enumerator = new UnavailableReceiverDiscovery().WatchAsync(default).GetAsyncEnumerator();
        var error = await Assert.ThrowsAsync<RoomFlowException>(() => enumerator.MoveNextAsync().AsTask());
        Assert.Equal(ErrorCode.DiscoveryUnavailable, error.Code);
    }

    [Fact]
    public async Task AudioAdaptersReportUnimplementedCapabilities()
    {
        var engine = new UnavailableAirPlayEngine();
        Assert.False(engine.Capabilities.Available);
        Assert.False(engine.Capabilities.SharedTimeline);
        Assert.False(engine.Capabilities.ExistingStereoPair);
        await Assert.ThrowsAsync<RoomFlowException>(() => engine.PairAsync(new("test-only:receiver"), default));
        await Assert.ThrowsAsync<RoomFlowException>(() => new UnavailableAudioRouting().PrepareAsync(default));
        await using var capture = new UnavailableSystemAudioCapture().StartAsync("test-only:endpoint",
            new(48000, AudioSampleType.Float32, AudioByteOrder.LittleEndian, [AudioChannel.Left, AudioChannel.Right]), default).GetAsyncEnumerator();
        await Assert.ThrowsAsync<RoomFlowException>(() => capture.MoveNextAsync().AsTask());
    }
}
