namespace RoomFlow.AirPlay.Containment;

public enum InventoryKind { KnownRootOnly, CompleteJobSnapshot, Unavailable, FinalEmptyJob }
public enum AccountingStatus { Complete, Incomplete, Fail }
public enum ProcessRole { RootHelper, Unknown, InertDescendant }
public enum ImageEvidenceStatus { PinnedLockedPayload, NotReadUnreviewedImage, Unavailable, RejectedPath }
public enum RelationshipStatus { BoundToRetainedOwner, BoundToRetainedMember, Unresolved, Unavailable }
public enum AccountingReason
{
    None, UnexpectedMember, UnknownRole, InventoryIncomplete, ImageUnavailable, RelationshipUnresolved,
    ObserverCoverageMissing, IdentityMismatch, ExitEvidenceMissing, LifetimeAccountingGap,
    FinalJobNotProvenEmpty, CleanupNotConfirmed, WrongRun, MissingRecord, CapacityExceeded,
    QueryFailed, UnstableInventory, AcknowledgementMissing, ReferencesNotReleased
}
public sealed record AccountingRequest(Guid RunId, string Source, string ManifestSha256, string WindowsBuild, string Case, string CasePolicy = "Inspection.RootHelperOnly.v1");
public sealed record AccountingBinding(int Schema, AccountingRequest Request, InertProcessIdentity Owner, Guid JobGeneration);
public sealed record JobAccountingQuery(bool Succeeded, uint TotalProcesses, uint ActiveProcesses, uint LimitTerminated, int NativeError);
public sealed record JobPidQuery(bool Succeeded, uint Assigned, uint Listed, uint Capacity, uint ReturnedBytes, int[] Pids, int NativeError);
public sealed record ProcessEvidence(int ObservedPid, InertProcessIdentity? Identity, bool MembershipVerified,
    string? ImagePath, ImageEvidenceStatus ImageStatus, string? Sha256, long? FileBytes,
    int? ParentPid, InertProcessIdentity? ParentIdentity, RelationshipStatus Relationship,
    ProcessRole Role, bool Retained, long Timestamp, AccountingReason Reason, int NativeError);
public sealed record JobSnapshot(AccountingBinding Binding, int Sequence, string Phase, InventoryKind Kind,
    long StartedAt, long EndedAt, long Frequency, JobAccountingQuery Before, JobPidQuery Pids,
    JobAccountingQuery After, ProcessEvidence[] Members, ProcessEvidence[] Ledger, AccountingStatus Status, AccountingReason Reason);
public sealed record ProcessExitEvidence(InertProcessIdentity Identity, string? ImagePath, ProcessWaitState Wait,
    long Timestamp, bool ExitQuerySucceeded, int? ExitCode, long? ExitTime, AccountingReason Reason, int NativeError);
public sealed record ObserverCoverage(ProcessEvidence Target, InertProcessIdentity? ObservedIdentity,
    string? ObservedImagePath, ImageEvidenceStatus ImageStatus, string? Sha256, ProcessWaitState Wait,
    long Timestamp, AccountingReason Reason, int NativeError, int? ObservedParentPid = null);
public sealed record CoverageReceipt(AccountingBinding Binding, int Sequence, ObserverCoverage[] Rows,
    InertProcessIdentity[] Retained, int OmissionCount, long Timestamp);
public sealed record OwnerExitReceipt(AccountingBinding Binding, ProcessEvidence[] Ledger, ProcessExitEvidence[] Exits,
    bool IpcDrained, long Timestamp);
public sealed record ObserverTerminalReceipt(AccountingBinding Binding, ProcessExitEvidence[] Exits,
    int OmissionCount, bool AllProcessReferencesReleased, long ReleasedAt, long Timestamp);
public sealed record FinalJobReceipt(AccountingBinding Binding, JobSnapshot Snapshot, bool OwnerProcessReferencesReleased,
    bool ObserverProcessReferencesReleased, long OwnerReferencesReleasedAt, long ObserverReferencesReleasedAt,
    AccountingReason Reason);
public sealed record ResourceReleaseReceipt(AccountingBinding Binding, bool IpcDrained, bool ProcessAndThreadReferencesReleased,
    bool JobClosed, bool OtherResourcesClosed, long Timestamp);
public sealed record ProcessAccountingResult(AccountingBinding Binding, JobSnapshot[] Snapshots, CoverageReceipt[] Coverage,
    OwnerExitReceipt? OwnerExits, ObserverTerminalReceipt? ObserverTerminal, FinalJobReceipt? FinalJob,
    ResourceReleaseReceipt? Release, InertLaunchReceipt? Launch, AccountingStatus Status, AccountingReason Reason, BlockedControlTrace? BlockedControl = null, RootProtocolTrace? ProtocolControl = null, InitializationTrace? Initialization = null,
    InertDescendantReceipt? Descendant = null);

public static class ProcessAccountingContract
{
    // String-only local path gate; unknown images are never opened or fingerprint-read.
    public static bool IsLocalImagePath(string? path) => path is { Length: > 3 and <= MaxImagePath } &&
        char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\' && !path.Contains('/') && path.IndexOf(':', 2) < 0;
    public const string Policy = "Inspection.RootHelperOnly.v1";
    public const int Schema = 2, MaxIdentities = 4, MaxSnapshots = 8, MaxJsonBytes = 32768, MaxImagePath = 1024;
}
