using RoomFlow.AirPlay.Helper;

namespace RoomFlow.AirPlay.Containment;

// Shared by actual observer and pure regression tests. No IO/Win32/file-existence heuristics.
public static class ContainmentCaseOracle
{
    private const HelperMilestone Admission = HelperMilestone.PeerFactsChecked | HelperMilestone.ClientPrefixRead | HelperMilestone.SidVerified;
    private const HelperMilestone Hello = Admission | HelperMilestone.HelloSent | HelperMilestone.HelloAccepted;
    private const HelperMilestone Inspect = Hello | HelperMilestone.InspectSent;
    private const HelperMilestone Complete = Inspect | HelperMilestone.InspectAccepted | HelperMilestone.RootExited;
    private static bool Has(ContainmentOwnerResult r, HelperMilestone flags) => (r.Milestones & flags) == flags;
    private static bool No(ContainmentOwnerResult r, HelperMilestone flags) => (r.Milestones & flags) == 0;

    public static bool Expected(ContainmentCase fault, ContainmentOwnerResult? r, bool observedExited,
        bool forcedCleanup, int completePeerCount, bool restrictedHostReady, string? expectedImage = null, string? expectedSha256 = null)
    {
        if (r is null || !r.Reaped || r.KillError != 0 || !observedExited || forcedCleanup) return false;
        bool created = r.HelperProcessId > 0 && r.HelperCreationTime > 0;
        bool complete = created && r.Outcome == "Inspected" && r.Stage == "Control" &&
            r.FailureReason == HelperRejectionReason.None && r.AccountingFailureReason == AccountingReason.None && r.PrimaryAccountingRejection is null && r.SecondaryAccountingRejection is null && Has(r, Complete) && r.ActualHelperExitCode.HasValue;
        bool replyRejected = created && r.Outcome == "ProtocolRejected" && r.Stage == "Control" &&
            Has(r, Admission | HelperMilestone.HelloSent | HelperMilestone.RootExited) &&
            No(r, HelperMilestone.HelloAccepted | HelperMilestone.InspectSent);
        bool initialization = r.Outcome == "InitializationRejected" && !created && No(r, Admission | HelperMilestone.HelloSent | HelperMilestone.InspectSent);
        return fault switch
        {
            ContainmentCase.Inspection => complete && !r.DeadlineExpired && r.WorkMilliseconds is >= 0 and < 20000 &&
                r.ReapMilliseconds is >= 0 and <= 3000 && expectedImage is not null && expectedSha256 is not null &&
                r.Accounting is { Status: AccountingStatus.Complete, Reason: AccountingReason.None } &&
                ProcessAccountingOracle.Qualify(r.Accounting, new(r.HelperProcessId, r.HelperCreationTime), expectedImage, expectedSha256) == AccountingReason.None,
            ContainmentCase.NoParallel => complete && r.ParallelReservationRejected && completePeerCount == 1,
            ContainmentCase.Descendant => complete && completePeerCount == 2,
            ContainmentCase.Deadline => created && r.DeadlineExpired && r.Stage == "Control" && Has(r, Inspect | HelperMilestone.RootExited) &&
                r.Outcome is "Cancelled" or "DeadlineExceeded" && r.FailureReason == HelperRejectionReason.None && r.ActualHelperExitCode == 0x504f33 &&
                r.WorkMilliseconds is >= 19500 and <= 20500 && r.ReapMilliseconds <= 3000,
            ContainmentCase.Cancellation => created && !r.DeadlineExpired && r.Outcome == "Cancelled" && r.Stage == "Control" &&
                Has(r, Inspect | HelperMilestone.RootExited) && r.FailureReason == HelperRejectionReason.None && r.ActualHelperExitCode == 0x504f33,
            ContainmentCase.CleanupTimeout => created && r.Outcome == "ExplicitReapRetry" && Has(r, Complete) &&
                r.QuarantineObserved && r.ParallelReservationRejected,
            ContainmentCase.HashMismatch => r.Outcome == "PackageRejected" && r.FailureReason == HelperRejectionReason.ManifestPinMismatch &&
                !created && r.Milestones == HelperMilestone.None,
            ContainmentCase.ChildCrash => created && r.Outcome == "Failed" && r.Stage == "Control" && Has(r, Inspect | HelperMilestone.RootExited) &&
                No(r, HelperMilestone.InspectAccepted) && r.FailureReason == HelperRejectionReason.PeerExited && r.ActualHelperExitCode == 17,
            ContainmentCase.MalformedControl => replyRejected && r.FailureReason == HelperRejectionReason.InvalidControlFrame,
            ContainmentCase.WrongNonce => replyRejected && r.FailureReason == HelperRejectionReason.ReplyNonceMismatch,
            ContainmentCase.WrongRequest => replyRejected && r.FailureReason == HelperRejectionReason.ReplyRequestMismatch,
            ContainmentCase.WrongPid => replyRejected && r.FailureReason == HelperRejectionReason.ReplyProcessMismatch,
            ContainmentCase.PeerPidMismatch => created && r.Outcome == "ProtocolRejected" && r.Stage == "PipePeer" &&
                No(r, Admission | HelperMilestone.HelloSent) && r.FailureReason == HelperRejectionReason.PeerPidMismatch && Has(r, HelperMilestone.RootExited),
            ContainmentCase.PeerSessionMismatch => created && r.Outcome == "ProtocolRejected" && r.Stage == "PipePeer" &&
                No(r, Admission | HelperMilestone.HelloSent) && r.FailureReason == HelperRejectionReason.PeerSessionMismatch && Has(r, HelperMilestone.RootExited),
            ContainmentCase.AttributeFailure => initialization && r.Stage == "Attributes" && r.LaunchFault == LaunchFault.UnknownAttribute && r.NativeError == 87 &&
                r.FailureReason == HelperRejectionReason.UnknownCreationAttributeRejected,
            ContainmentCase.InheritanceFailure => initialization && r.Stage == "Attributes" && r.LaunchFault == LaunchFault.InvalidInheritedHandle &&
                r.FailureReason == HelperRejectionReason.InvalidInheritedHandleList && r.NativeError == 0,
            ContainmentCase.CreateFailure => initialization && r.Stage == "CreateProcess" && r.LaunchFault == LaunchFault.MissingWorkingDirectory &&
                r.NativeError is 3 or 267 && r.FailureReason == HelperRejectionReason.MissingWorkingDirectoryRejected,
            ContainmentCase.ContainmentFailure => initialization && r.Stage == "CreateProcess" && r.LaunchFault == LaunchFault.InvalidJobHandle &&
                r.NativeError is 6 or 87 && r.FailureReason == HelperRejectionReason.JobListRejected,
            ContainmentCase.NestingFailure => initialization && r.Stage == "CreateProcess" && r.LaunchFault == LaunchFault.RestrictedHostNesting &&
                r.NativeError == 5 && r.FailureReason == HelperRejectionReason.RestrictedNestingRejected && restrictedHostReady,
            ContainmentCase.AclMismatch => created && r.Stage == "PipePeer" && r.DeadlineExpired &&
                r.Outcome is "Cancelled" or "DeadlineExceeded" && r.FailureReason == HelperRejectionReason.None &&
                No(r, Admission | HelperMilestone.HelloSent | HelperMilestone.InspectSent) && Has(r, HelperMilestone.RootExited) && r.ActualHelperExitCode == 23,
            _ => false // Death cases require the separate exact-identity/live/latch oracle.
        };
    }
}
