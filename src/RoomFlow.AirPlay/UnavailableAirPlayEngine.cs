using RoomFlow.Core;

namespace RoomFlow.AirPlay;

public sealed class UnavailableAirPlayEngine : IAirPlayEngine
{
    public EngineCapabilities Capabilities { get; } = new(false, false, false, false, "AirPlay-motorn är inte implementerad.");
    private static RoomFlowException Missing() => new(ErrorCode.EngineUnavailable, "AirPlay-motorn är inte implementerad.");
    public Task PairAsync(ReceiverId receiver, CancellationToken cancellationToken) => Task.FromException(Missing());
    public Task PrepareGroupAsync(SessionRequest request, AudioFormat format, CancellationToken cancellationToken) => Task.FromException(Missing());
    public Task SendAudioAsync(AudioFrame frame, CancellationToken cancellationToken) => Task.FromException(Missing());
    public Task<int> SetVolumeAsync(ReceiverId receiver, int requestedEffective, CancellationToken cancellationToken) => Task.FromException<int>(Missing());
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task<DelayState> SetReceiverDelayAsync(ReceiverId receiver, ReceiverDelay requested,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromException<DelayState>(new RoomFlowException(ErrorCode.LiveDelayUnsupported,
            "Löpande delayjustering är inte implementerad."));
    }
}
