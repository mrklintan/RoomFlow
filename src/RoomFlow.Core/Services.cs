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

public interface ISystemAudioCaptureReadiness
{
    Task Ready { get; }
}

public sealed record RoutingLease(Guid TransactionId, string CaptureEndpointId);
public interface IAudioRouting
{
    Task<RoutingLease> PrepareAsync(CancellationToken cancellationToken);
    Task CommitAsync(RoutingLease lease, CancellationToken cancellationToken);
    Task RestoreAsync(RoutingLease lease, CancellationToken cancellationToken);
    Task RecoverAsync(CancellationToken cancellationToken);
}

public interface IAudioRoutingLifetime
{
    // Faults when the active routing transaction loses coverage or ownership.
    Task Failure { get; }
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

// Snapshot only: absence never triggers reconnect, and stereo members remain one ID.
public interface IActiveReceiverSessions
{
    System.Collections.Immutable.ImmutableArray<ReceiverId> ActiveReceivers { get; }
}

public sealed record ReceiverStreamTelemetry(bool Active, int Volume, int AppliedDelay, bool DelaySettled,
    long InputFrames, long NonzeroSamples, int Peak, long EncodedUnits, long SentUnits, long SentBytes, int Fault, System.Collections.Immutable.ImmutableArray<MemberClockTelemetry> PreparationClock = default,ReceiverCleanupTelemetry? Cleanup=null);
public sealed record ReceiverCleanupTelemetry(int? TeardownAttempted,int? TeardownAcknowledged,bool? ControlJoined,bool? ClockStopped,bool ProcessReaped,bool ProtocolStopAcknowledged);
public enum ReceiverTimingRole { Unqualified, ForeignMaster, LocalSender, ConflictingEvidence }
public sealed record MemberClockTelemetry(int Member, bool Observed, int Samples, int FreshSamples, bool ClockActivityFresh, bool Qualified, int TrackedClocks, int Stage, long SyncSeen=0, long FollowUpSeen=0, long OneStepSeen=0, bool AnnounceBindingFresh=false, ReceiverTimingRole TimingRole=ReceiverTimingRole.Unqualified, long ProbeSeen=0,long ProbeAnswered=0,int FreshProbeSamples=0,bool ProbeSettled=false,bool SenderClockAdvertised=false, PtpPacketTelemetry? Packets=null);
// Socket observations only. No field contributes to receiver readiness.
public sealed record PtpPacketTelemetry(uint TxCycles,uint TxFailedCycles,uint TxAnnounces,uint RxEvent,uint RxGeneral,uint RxEnvelopeRejected,uint RxIgnored,uint ProbeRequests,uint ProbeRejected,uint ProbeResponses);
public interface IReceiverStreamTelemetry
{
    ReceiverStreamTelemetry? GetTelemetry(ReceiverId receiver) => null;
}
