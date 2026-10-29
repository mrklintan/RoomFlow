namespace RoomFlow.AirPlay.Helper;

public enum HelperRejectionReason
{
    None, InvalidControlFrame, ReplyNonceMismatch, ReplyRequestMismatch, ReplyProcessMismatch,
    ReplyKindMismatch, PeerExited, PeerPidMismatch, PeerSessionMismatch, PeerSidMismatch,
    PeerSidUnavailable, AdmissionPrefixInvalid, InvalidInheritedHandleList, NativeInitializationFailed,
    ManifestPinMismatch, UnknownCreationAttributeRejected, MissingWorkingDirectoryRejected,
    JobListRejected, RestrictedNestingRejected, ExpectedFaultNotInstalled
}

// Only finite identifiers and numeric OS errors; never payloads/SIDs/nonces/inner exceptions.
public sealed class HelperRejectionException(HelperRejectionReason reason, int nativeError = 0)
    : IOException("Helper rejected: " + reason)
{
    public HelperRejectionReason Reason { get; } = reason;
    public int NativeError { get; } = nativeError;
}

public static class HelperReplyValidator
{
    public static void Validate(HelperControlPacket request, HelperControlPacket reply)
    {
        if (reply.SessionId != request.SessionId) throw new HelperRejectionException(HelperRejectionReason.ReplyNonceMismatch);
        if (reply.RequestId != request.RequestId) throw new HelperRejectionException(HelperRejectionReason.ReplyRequestMismatch);
        if (reply.ProcessId != request.ProcessId) throw new HelperRejectionException(HelperRejectionReason.ReplyProcessMismatch);
        var expected = request.Kind == HelperControlKind.Inspect ? HelperControlKind.Inspected : HelperControlKind.Hello;
        if (reply.Kind != expected) throw new HelperRejectionException(HelperRejectionReason.ReplyKindMismatch);
    }
}
