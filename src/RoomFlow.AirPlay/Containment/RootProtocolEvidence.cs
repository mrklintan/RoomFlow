using RoomFlow.AirPlay.Helper;

namespace RoomFlow.AirPlay.Containment;

public enum RootFaultSite { HelperHelloReply, HelperInspectExit, OwnerPipePeer }
// Values describe sanitized predicates over actual input/mutation/OS peer facts, never nonce/SID/packet bytes.
public sealed record RootFaultEntry(AccountingBinding Binding, InertProcessIdentity Root, RootFaultSite Site,
    long InputValidatedAt, long InstalledAt, bool IntendedMutationVerified, bool ActualPeerMatchesRoot,
    bool ActualSessionsMatch, bool RetainedRootAlive, bool ExpectedPidMatches, bool ExpectedSessionMatches);
public sealed record RootFaultObservation(AccountingBinding Binding, HelperRejectionReason Reason, string Stage, long Timestamp);
public sealed record RootProtocolTrace(AccountingBinding Binding, BlockedControlTrace Stop,
    long HelloWriteStartedAt, long HelloWrittenAt, RootFaultEntry? Entry, RootFaultObservation? Observation);

public static class RootProtocolOracle
{
    public static HelperRejectionReason Reason(ContainmentCase value) => value switch
    {
        ContainmentCase.ChildCrash => HelperRejectionReason.PeerExited,
        ContainmentCase.MalformedControl => HelperRejectionReason.InvalidControlFrame,
        ContainmentCase.WrongNonce => HelperRejectionReason.ReplyNonceMismatch,
        ContainmentCase.WrongRequest => HelperRejectionReason.ReplyRequestMismatch,
        ContainmentCase.WrongPid => HelperRejectionReason.ReplyProcessMismatch,
        ContainmentCase.PeerPidMismatch => HelperRejectionReason.PeerPidMismatch,
        ContainmentCase.PeerSessionMismatch => HelperRejectionReason.PeerSessionMismatch,
        _ => HelperRejectionReason.ExpectedFaultNotInstalled
    };
    public static bool Valid(ProcessAccountingResult a, InertProcessIdentity root)
    {
        if (!Enum.TryParse<ContainmentCase>(a.Binding.Request.Case, out var value) || !ContainmentCasePolicy.IsProtocol(value) ||
            !ContainmentCasePolicy.ValidRequest(a.Binding.Request) || a.BlockedControl is not null ||
            a.ProtocolControl is not { } p || p.Entry is not { } e || p.Observation is not { } observed ||
            p.Binding != a.Binding || e.Binding != a.Binding || observed.Binding != a.Binding || e.Root != root ||
            !e.IntendedMutationVerified || e.InputValidatedAt <= 0 || e.InstalledAt < e.InputValidatedAt ||
            observed.Timestamp < e.InstalledAt || observed.Reason != Reason(value) ||
            observed.Stage != (ContainmentCasePolicy.IsPeer(value) ? "PipePeer" : "Control")) return false;
        var t = p.Stop;
        if (t.Binding != a.Binding || t.Helper is not null || t.Frequency <= 0 || t.ArmedAt <= 0 ||
            t.ArmedAt > long.MaxValue - 20d * t.Frequency || t.WorkDueAt != t.ArmedAt + 20 * t.Frequency ||
            t.First is not { Trigger: StopTrigger.ExplicitStop } first || first.Timestamp < observed.Timestamp ||
            first.Timestamp >= t.WorkDueAt || t.TerminationLatch != first.Timestamp ||
            t.CancellationScheduledAt != 0 || t.CancellationDueAt != 0 || t.CancellationFiredAt != 0 || t.CancellationTimerDrainedAt != 0 ||
            t.IoDrainedAt < first.Timestamp || a.Launch is null || t.ArmedAt > a.Launch.StartedAt ||
            a.Snapshots.Length != ContainmentCasePolicy.Phases(value.ToString()).Length || a.Coverage.Length != a.Snapshots.Length ||
            a.Snapshots.Any(s => s.Frequency != t.Frequency) || a.FinalJob is null || a.OwnerExits is null || a.ObserverTerminal is null || a.Release is null)
            return false;
        bool peer = ContainmentCasePolicy.IsPeer(value), crash = value == ContainmentCase.ChildCrash;
        if (e.Site != (peer ? RootFaultSite.OwnerPipePeer : crash ? RootFaultSite.HelperInspectExit : RootFaultSite.HelperHelloReply) ||
            e.InputValidatedAt < a.Coverage[^1].Timestamp) return false;
        if (peer)
        {
            if (p.HelloWriteStartedAt != 0 || p.HelloWrittenAt != 0 || t.InspectWriteStartedAt != 0 || t.InspectWrittenAt != 0 ||
                !e.ActualPeerMatchesRoot || !e.ActualSessionsMatch || !e.RetainedRootAlive ||
                e.ExpectedPidMatches != (value != ContainmentCase.PeerPidMismatch) ||
                e.ExpectedSessionMatches != (value != ContainmentCase.PeerSessionMismatch)) return false;
        }
        else
        {
            if (e.ActualPeerMatchesRoot || e.ActualSessionsMatch || e.RetainedRootAlive || e.ExpectedPidMatches || e.ExpectedSessionMatches ||
                p.HelloWriteStartedAt < a.Coverage[2].Timestamp || p.HelloWrittenAt < p.HelloWriteStartedAt ||
                p.HelloWrittenAt > observed.Timestamp) return false;
            if (crash ? t.InspectWriteStartedAt < a.Coverage[^1].Timestamp || t.InspectWrittenAt < t.InspectWriteStartedAt ||
                    t.InspectWrittenAt > observed.Timestamp || e.InputValidatedAt < t.InspectWriteStartedAt :
                t.InspectWriteStartedAt != 0 || t.InspectWrittenAt != 0 || e.InputValidatedAt < p.HelloWriteStartedAt) return false;
        }
        var owner = a.OwnerExits; var observer = a.ObserverTerminal; var final = a.FinalJob;
        if (a.Snapshots.Append(final.Snapshot).Any(s => s.Before.NativeError != 0 || s.Pids.NativeError != 0 || s.After.NativeError != 0 ||
                s.Members.Concat(s.Ledger).Any(row => row.NativeError != 0)) || a.Coverage.Any(c => c.Rows.Any(row => row.NativeError != 0)) ||
            final.Reason != AccountingReason.None || owner.Exits.Length != 1 || observer.Exits.Length != 1 ||
            owner.Exits[0].NativeError != 0 || observer.Exits[0].NativeError != 0 ||
            owner.Exits[0].ExitCode != observer.Exits[0].ExitCode || owner.Exits[0].ExitTime != observer.Exits[0].ExitTime ||
            owner.Timestamp < t.IoDrainedAt || owner.Timestamp < first.Timestamp || observer.Timestamp < owner.Timestamp ||
            (observer.Timestamp - owner.Timestamp) / (double)t.Frequency > .5 || a.Release.Timestamp < first.Timestamp ||
            (a.Release.Timestamp - first.Timestamp) / (double)t.Frequency > 3) return false;
        long ack = observer.Timestamp - owner.Timestamp;
        for (int i = 0; i < a.Snapshots.Length; i++)
        {
            long elapsed = a.Coverage[i].Timestamp - a.Snapshots[i].EndedAt;
            if (elapsed < 0 || elapsed / (double)t.Frequency > 1 ||
                i > 0 && a.Snapshots[i].StartedAt < a.Coverage[i - 1].Timestamp) return false;
            ack += elapsed;
        }
        return ack / (double)t.Frequency <= 2;
    }

    public static bool Expected(ContainmentCase value, ContainmentOwnerResult r, string? image, string? hash)
    {
        if (!ContainmentCasePolicy.IsProtocol(value) || image is null || hash is null || r.Accounting is not { } a ||
            a.Binding.Request.Case != value.ToString() || r.DeadlineExpired || r.QuarantineObserved || r.NativeError != 0 ||
            r.PrimaryAccountingRejection is not null || r.SecondaryAccountingRejection is not null || r.AccountingFailureReason != AccountingReason.None ||
            r.FailureReason != Reason(value) || r.ActualHelperExitCode != ContainmentCasePolicy.ExitCode(value.ToString()) ||
            r.ReapMilliseconds is < 0 or > 3000 || r.WorkMilliseconds is < 0 or >= 20000 ||
            ProcessAccountingOracle.Qualify(a, new(r.HelperProcessId, r.HelperCreationTime), image, hash) != AccountingReason.None) return false;
        bool peer = ContainmentCasePolicy.IsPeer(value), crash = value == ContainmentCase.ChildCrash;
        const HelperMilestone admission = HelperMilestone.PeerFactsChecked | HelperMilestone.ClientPrefixRead | HelperMilestone.SidVerified;
        var required = HelperMilestone.RootExited | (peer ? HelperMilestone.None : admission | HelperMilestone.HelloSent) |
            (crash ? HelperMilestone.HelloAccepted | HelperMilestone.InspectSent : HelperMilestone.None);
        var forbidden = HelperMilestone.InspectAccepted | (crash ? HelperMilestone.None : HelperMilestone.HelloAccepted | HelperMilestone.InspectSent) |
            (peer ? admission | HelperMilestone.HelloSent : HelperMilestone.None);
        var t = a.ProtocolControl!.Stop;
        return r.Stage == (peer ? "PipePeer" : "Control") && r.Outcome == (crash ? "Failed" : "ProtocolRejected") &&
            (r.Milestones & required) == required && (r.Milestones & forbidden) == 0 &&
            r.WorkMilliseconds == (long)(1000 * ((t.First!.Timestamp - t.ArmedAt) / (double)t.Frequency));
    }
}
