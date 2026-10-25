namespace RoomFlow.Core;

public interface IReceiverDiscovery
{
    IAsyncEnumerable<DiscoveryChange> WatchAsync(CancellationToken cancellationToken);
}

public sealed record EngineCapabilities(bool Available, bool SharedTimeline, bool ExistingStereoPair,
    bool ContinuousLiveDelay, string Status);
public interface IAirPlayEngine : IReceiverDelayController
{
    EngineCapabilities Capabilities { get; }
    Task PairAsync(ReceiverId receiver, CancellationToken cancellationToken);
    Task PrepareGroupAsync(SessionRequest request, AudioFormat format, CancellationToken cancellationToken);
    Task SendAudioAsync(AudioFrame frame, CancellationToken cancellationToken);
    Task<int> SetVolumeAsync(ReceiverId receiver, int requestedEffective, CancellationToken cancellationToken);
    Task StopAsync(CancellationToken cancellationToken);
}

public interface ISystemAudioCapture
{
    IAsyncEnumerable<AudioFrame> StartAsync(string endpointId, AudioFormat format, CancellationToken cancellationToken);
    Task StopAsync(CancellationToken cancellationToken);
}

public sealed record RoutingLease(Guid TransactionId, string CaptureEndpointId);
public interface IAudioRouting
{
    Task<RoutingLease> PrepareAsync(CancellationToken cancellationToken);
    Task CommitAsync(RoutingLease lease, CancellationToken cancellationToken);
    Task RestoreAsync(RoutingLease lease, CancellationToken cancellationToken);
    Task RecoverAsync(CancellationToken cancellationToken);
}

// Implementations must protect persistent credentials with DPAPI CurrentUser.
// Secrets are deliberately absent from receiver/session DTOs and diagnostics.
public interface ICredentialStore
{
    Task<byte[]?> LoadAsync(ReceiverId receiver, CancellationToken cancellationToken);
    Task SaveAsync(ReceiverId receiver, ReadOnlyMemory<byte> secret, CancellationToken cancellationToken);
    Task DeleteAsync(ReceiverId receiver, CancellationToken cancellationToken);
}

public interface IDiagnostics
{
    void Record(ErrorCode code);
    Task ExportSanitizedAsync(Stream destination, CancellationToken cancellationToken);
}
