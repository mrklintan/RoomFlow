namespace RoomFlow.AirPlay.Containment;

// Written by the authenticated root only after its retained leaf completes nonactivating Hello/Inspect.
// The leaf inherits Job membership from the root, never a Job handle. No activation opcode exists.
public sealed record InertDescendantReceipt(AccountingBinding Binding, InertProcessIdentity Root,
    InertProcessIdentity Leaf, string Image, string Sha256, uint CreationFlags, int InheritedHandleCount,
    bool InheritedRootOnly, bool AutomaticJobInheritance, bool ApiSucceeded, int NativeError,
    long StartedAt, long ReturnedAt, long RetainedAt, long ResumedAt, long AuthenticatedAt,
    HelperMilestone Milestones, bool RootProcessReferencesReleased, long ReferencesReleasedAt);

public static class RetainedTreeContract
{
    public const uint LeafCreationFlags = InertLaunchContract.CreationFlags;
    public static bool Valid(InertDescendantReceipt? receipt, AccountingBinding binding,
        InertProcessIdentity root, string image, string hash, long observedAt) => receipt is { } r &&
        ContainmentCasePolicy.ValidRequest(binding.Request) && ContainmentCasePolicy.HasDescendant(Enum.Parse<ContainmentCase>(binding.Request.Case)) &&
        r.Binding == binding && r.Root == root && r.Leaf.ProcessId > 0 && r.Leaf.ProcessId != root.ProcessId &&
        r.Leaf.ProcessId != binding.Owner.ProcessId && r.Leaf.CreationTime > root.CreationTime &&
        r.Image == image && r.Sha256 == hash && r.CreationFlags == LeafCreationFlags && r.InheritedHandleCount == 1 &&
        r.InheritedRootOnly && r.AutomaticJobInheritance && r.ApiSucceeded && r.NativeError == 0 &&
        r.StartedAt > 0 && r.ReturnedAt >= r.StartedAt && r.RetainedAt >= r.ReturnedAt &&
        r.ResumedAt >= r.RetainedAt && r.AuthenticatedAt >= r.ResumedAt &&
        r.Milestones == (HelperMilestone.PeerFactsChecked | HelperMilestone.ClientPrefixRead | HelperMilestone.SidVerified |
            HelperMilestone.HelloSent | HelperMilestone.HelloAccepted | HelperMilestone.InspectSent | HelperMilestone.InspectAccepted) &&
        r.RootProcessReferencesReleased && r.ReferencesReleasedAt >= r.AuthenticatedAt && r.ReferencesReleasedAt <= observedAt;

    public static AccountingReason RoleFailure(ProcessEvidence row, AccountingBinding binding, InertProcessIdentity root,
        InertDescendantReceipt? leaf, string image, string hash, long observedAt)
    {
        if (row.Identity == root) return ProcessAccountingOracle.RoleFailure(row, root, binding.Owner, image, hash);
        if (!Valid(leaf, binding, root, image, hash, observedAt) || row.Identity != leaf!.Leaf ||
            row.ObservedPid != leaf.Leaf.ProcessId || row.Role != ProcessRole.InertDescendant) return AccountingReason.UnexpectedMember;
        if (!row.Retained || !row.MembershipVerified || row.Reason != AccountingReason.None) return AccountingReason.IdentityMismatch;
        if (row.ImagePath != image || row.ImageStatus != ImageEvidenceStatus.PinnedLockedPayload || row.Sha256 != hash || row.FileBytes is null or <= 0)
            return AccountingReason.ImageUnavailable;
        return row.ParentIdentity == root && row.ParentPid == root.ProcessId && row.Relationship == RelationshipStatus.BoundToRetainedMember
            ? AccountingReason.None : AccountingReason.RelationshipUnresolved;
    }
}

// Binding and sequence are mandatory constructor fields, separate from historical unbound checkpoints.
public sealed record InstrumentedDeathPoint(AccountingBinding Binding, ContainmentCheckpoint Checkpoint, int SnapshotSequence);
public sealed record InstrumentedDeathEvidence(AccountingBinding Binding, InstrumentedDeathPoint Point,
    JobSnapshot[] Snapshots, CoverageReceipt[] Coverage, InertLaunchReceipt Launch, InertDescendantReceipt? Descendant,
    InertProcessObservation[] Before, InertProcessObservation[] After, ProcessExitEvidence[] Exits,
    long KillRequestedAt, long KillReturnedAt, long Frequency, long LatchBefore, long LatchAfter,
    bool OwnerAliveBefore, bool KillInjected, bool OwnerExited, bool ForcedCleanup,
    bool ObserverReferencesReleased, long ReferencesReleasedAt);

public static class InstrumentedDeathOracle
{
    public static bool Ready(InstrumentedDeathPoint point, JobSnapshot[] snapshots, CoverageReceipt[] coverage,
        InertLaunchReceipt? launch, InertDescendantReceipt? descendant, AccountingBinding binding,
        InertProcessIdentity root, string image, string hash)
    {
        if (!ContainmentCasePolicy.ValidRequest(binding.Request) || binding.Schema != ProcessAccountingContract.Schema ||
            binding.Request.RunId == Guid.Empty || binding.JobGeneration == Guid.Empty || point.Binding != binding ||
            !Enum.TryParse<ContainmentCase>(binding.Request.Case, out var value) || !ContainmentCasePolicy.IsDeath(value)) return false;
        string[] phases = ContainmentCasePolicy.Phases(value.ToString());
        var phase = point.Checkpoint;
        if (phase.Phase != ContainmentCasePolicy.DeathPhase(value) || phase.Owner != binding.Owner ||
            phase.InventoryKind != InventoryKind.CompleteJobSnapshot || point.SnapshotSequence != phases.Length - 1 ||
            snapshots.Length != phases.Length || coverage.Length != phases.Length ||
            !InertLaunchContract.Valid(launch, binding, root, image, hash, phase.Timestamp) ||
            !phase.PreResumeMembershipVerified || !phase.JobOwnerHandleNonInheritable || !phase.InheritedParentHandleVerified) return false;
        for (int index = 0; index < phases.Length; index++)
        {
            var s = snapshots[index];
            int count = index == 0 ? 0 : ContainmentCasePolicy.HasDescendant(value) && index >= 4 ? 2 : 1;
            if (s.Binding != binding || s.Phase != phases[index] || s.Sequence != index ||
                s.Kind != InventoryKind.CompleteJobSnapshot || s.Frequency != snapshots[0].Frequency ||
                s.EndedAt > phase.Timestamp || (index > 0 && s.StartedAt < snapshots[index - 1].EndedAt) ||
                ProcessAccountingOracle.SnapshotFailure(s) != AccountingReason.None || s.Members.Length != count || s.Ledger.Length != count ||
                ProcessAccountingOracle.CoverageFailure(s, coverage[index]) != AccountingReason.None) return false;
            if (s.Ledger.Any(row => RetainedTreeContract.RoleFailure(row, binding, root, descendant, image, hash, s.StartedAt) != AccountingReason.None)) return false;
        }
        if (ContainmentCasePolicy.HasDescendant(value) != (descendant is not null)) return false;
        var identities = snapshots[^1].Ledger.Select(row => row.Identity!).ToArray();
        return phase.Children.Length == identities.Length && phase.Children.Distinct().Count() == identities.Length &&
            phase.Children.All(identities.Contains) && phase.Timestamp >= coverage[^1].Timestamp;
    }

    public static bool Expected(InstrumentedDeathEvidence e, string image, string hash)
    {
        if (!Ready(e.Point, e.Snapshots, e.Coverage, e.Launch, e.Descendant, e.Binding, e.Launch.Root, image, hash) ||
            e.Frequency != e.Snapshots[0].Frequency || e.KillRequestedAt <= 0 || !e.OwnerExited || !e.ObserverReferencesReleased ||
            e.ReferencesReleasedAt < e.KillReturnedAt || (e.ReferencesReleasedAt - e.KillRequestedAt) / (double)e.Frequency > 3 ||
            !ParentDeathOracle.CanInject(e.Point.Checkpoint, e.Point.Checkpoint.Phase, e.Binding.Owner,
                e.Point.Checkpoint.Children.Length, e.Before, e.KillRequestedAt, e.Frequency, e.LatchBefore, e.OwnerAliveBefore) ||
            !ParentDeathOracle.ConfirmsPostKill(e.Point.Checkpoint, e.Before, e.After, e.KillRequestedAt, e.KillReturnedAt,
                e.Frequency, e.KillInjected, e.LatchBefore, e.LatchAfter, e.ForcedCleanup) ||
            e.Exits.Length != e.Point.Checkpoint.Children.Length || e.Exits.Select(row => row.Identity).Distinct().Count() != e.Exits.Length) return false;
        foreach (var identity in e.Point.Checkpoint.Children)
        {
            var rows = e.Exits.Where(row => row.Identity == identity).ToArray();
            if (rows.Length != 1 || rows[0] is not { Wait: ProcessWaitState.Exited, ExitQuerySucceeded: true, Reason: AccountingReason.None, ExitCode: not null } row ||
                row.ImagePath != image || row.ExitTime <= identity.CreationTime || row.ExitTime is null || row.NativeError != 0 ||
                row.Timestamp < e.KillRequestedAt || (row.Timestamp - e.KillRequestedAt) / (double)e.Frequency > 3 ||
                e.ReferencesReleasedAt < row.Timestamp) return false;
        }
        return true;
    }
}
