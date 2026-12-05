using System.Collections.Immutable;

namespace RoomFlow.Core;

public enum SessionPhase { Idle, Discovering, Ready, Preparing, Streaming, Stopping, Recovering, Faulted, Closed }
public enum SessionStartResult { Started, AlreadyStreaming, Cancelled, Failed }
public enum ErrorCode
{
    DiscoveryUnavailable, EngineUnavailable, PairingRequired, PairingRejected,
    UnsupportedReceiver, StereoUnsupported, ClockSyncFailed, CaptureFailed,
    RoutingFailed, EngineExited, RestoreFailed, SessionFailed, LiveDelayUnsupported, AudioHostOutputTimeout
}

public enum PreparationCheckpoint { Unknown, BeforeAuthorization, AfterAuthorization, BeforeHostConnect, AfterHostConnect, AfterReceiverPrepare, BeforeCapture, BeforeRoutingCommit, DuringAuthorization, BeforeCoordinatorStart }
public enum ReceiverTargetChange { None, UnavailableOrOverlapping, LogicalMembership, IdentityOrKind, EndpointInventory, AuthenticationAdvertisement, ServiceAdvertisement }
public sealed record SessionError(ErrorCode Code, string Message, PreparationCheckpoint PreparationCheckpoint=PreparationCheckpoint.Unknown, ReceiverTargetChange TargetChange=ReceiverTargetChange.None, PreparationFailureDetails? Preparation=null);
public sealed class RoomFlowException(ErrorCode code, string message, Exception? innerException=null) : Exception(message,innerException)
{
    public ErrorCode Code { get; } = code;
    public PreparationCheckpoint PreparationCheckpoint { get; init; }
    public ReceiverTargetChange TargetChange { get; init; }
    public PreparationFailureDetails? Preparation { get; init; }
    public ReceiverTargetComparison? TargetComparison { get; init; }
}

public sealed record ReceiverSelection
{
    public ReceiverId Id { get; }
    public VolumeState Volume { get; }
    public ReceiverDelay Delay { get; }
    public ReceiverSelection(ReceiverId id, VolumeState volume, ReceiverDelay? delay = null)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(volume);
        Id = id;
        Volume = volume;
        Delay = delay ?? ReceiverDelay.Zero;
    }
}
public sealed record SessionRequest
{
    public ImmutableArray<ReceiverSelection> Receivers { get; }
    public SessionReceiverCatalog? Targets { get; private init; }
    public SessionRequest CaptureTargets(IReceiverCatalog discovery) =>
        this with { Targets = new SessionReceiverCatalog(discovery, Receivers.Select(room => room.Id)) };
    public SessionRequest(IEnumerable<ReceiverSelection> receivers)
    {
        ArgumentNullException.ThrowIfNull(receivers);
        Receivers = receivers.ToImmutableArray();
        if (Receivers.IsEmpty || Receivers.Any(r => r is null || r.Id is null || r.Volume is null))
            throw new ArgumentException("Select at least one valid receiver.", nameof(receivers));
        if (Receivers.Select(r => r.Id).Distinct().Count() != Receivers.Length)
            throw new ArgumentException("Receiver identities must be unique.", nameof(receivers));
    }
}

public sealed record SessionSnapshot(SessionPhase Phase, ImmutableArray<ReceiverId> Selected,
    ImmutableArray<ReceiverId> Active, ImmutableArray<SessionError> Errors, bool RoutingOwned,
    long FramesSent, bool IsClosed)
{
    public static SessionSnapshot Initial { get; } = new(SessionPhase.Idle, [], [], [], false, 0, false);
    public bool CleanupPending { get; init; }
    // Historical last explicit attempt, independent of current cleanup/phase.
    public SessionError? LastAttemptFailure { get; init; }
}

public interface ISessionCoordinator : IReceiverDelayController, IReceiverStreamTelemetry
{
    SessionSnapshot Snapshot { get; }
    Task<SessionStartResult> StartAsync(SessionRequest request, CancellationToken cancellationToken = default);
    Task StopAsync(CancellationToken cancellationToken = default);
    Task CloseAsync(CancellationToken cancellationToken = default);
    Task<int> SetReceiverVolumeAsync(ReceiverId receiver, VolumeState requested,
        CancellationToken cancellationToken = default);
}
