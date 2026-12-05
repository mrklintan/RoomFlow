namespace RoomFlow.Core;

public interface IReceiverAuthorization
{
    bool CleanupPending { get; }
    PairSetupAttempt? LastAttempt => null;
    ReceiverAuthorizationInfo GetInfo(ReceiverId receiver) => new(ReceiverAuthorizationMode.PinSetup, "Receiver PIN setup may be required.");
    Task EnsureForStartAsync(IEnumerable<ReceiverId> logicalReceivers, CancellationToken cancellationToken);
    Task EnsureForStartAsync(SessionRequest request, CancellationToken token) =>
        EnsureForStartAsync(request.Receivers.Select(room => room.Id), token);
    Task AuthorizeAsync(ReceiverId logicalReceiver, CancellationToken cancellationToken);
    Task StopAsync(CancellationToken cancellationToken);
}

public interface IReceiverPinPrompt
{
    Task<string?> RequestAsync(string receiverDisplayName, CancellationToken cancellationToken);
}

public interface IAtomicCredentialStore : ICredentialStore
{
    // Never replace an existing controller identity during first authorization.
    Task<bool> SaveIfMissingAsync(ReceiverId receiver, ReadOnlyMemory<byte> secret, CancellationToken cancellationToken);
    Task<bool> IsEmptyAsync(CancellationToken cancellationToken);
}

public enum ReceiverAuthorizationMode { Blocked, PinSetup, EncryptedSession }
public sealed record ReceiverAuthorizationInfo(ReceiverAuthorizationMode Mode, string Message);

// Scalar-only last explicit setup attempt. No device identifiers or human PIN.
public enum PairSetupStage { Unknown, Connect, PinStart, InitialChallenge, PinEntry, PinProof, IdentityExchange, Complete }
public enum PairSetupOutcome { InProgress, Succeeded, TransportFailed, HttpRejected, TlvRejected, ProtocolInvalid, CryptoRejected, Cancelled }
public enum PairSetupTransportIssue { None, Timeout, InvalidFraming, PeerClosed, Other }
public sealed record PairSetupProgress(PairSetupStage Stage, PairSetupOutcome Outcome, int? HttpStatus, int? TlvError,
    PairSetupTransportIssue TransportIssue, bool HostRequestedPin, bool HttpAuthentication, bool PinRequestReachedApp=false, PairSetupFramingIssue FramingIssue=PairSetupFramingIssue.None, HttpResponseProtocol ResponseProtocol=HttpResponseProtocol.Unknown, HttpResponseFraming ResponseFraming=HttpResponseFraming.Unknown, bool ResponseCSeqPresent=false);
public sealed record PairSetupAttempt(long Attempt, int MemberOrdinal, bool HapAdvertised, bool LegacyAdvertised, PairSetupProgress Progress);

public enum PairSetupFramingIssue { None, StatusLine, HeaderSyntax, HeaderLimit, InvalidLength, AmbiguousLength, UnsupportedTransfer, InvalidChunk, BodyLimit, IncompleteBody, InvalidCSeq, MismatchedCSeq, InterimLimit, UnsupportedProtocol, InvalidTrailer, ExcessResponseBytes, EncryptedFrameCapacity, EncryptedIntegrity }
public enum HttpResponseProtocol { Unknown, Http10, Http11, Rtsp10 }
public enum HttpResponseFraming { Unknown, ContentLength, Chunked, NoBody, CloseDelimited }
