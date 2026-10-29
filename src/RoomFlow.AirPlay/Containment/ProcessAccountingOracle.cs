namespace RoomFlow.AirPlay.Containment;

public static class ProcessAccountingOracle
{
    public static AccountingReason SnapshotFailure(JobSnapshot snapshot)
    {
        var before = snapshot.Before; var after = snapshot.After; var pids = snapshot.Pids;
        if (snapshot.Kind is not (InventoryKind.CompleteJobSnapshot or InventoryKind.FinalEmptyJob) ||
            snapshot.Status != AccountingStatus.Complete || !before.Succeeded || !after.Succeeded || !pids.Succeeded)
            return AccountingReason.InventoryIncomplete;
        if (snapshot.Sequence is < 0 or >= ProcessAccountingContract.MaxSnapshots || snapshot.Frequency <= 0 ||
            snapshot.StartedAt <= 0 || snapshot.EndedAt < snapshot.StartedAt || pids.Capacity != 4 ||
            pids.Assigned != pids.Listed || pids.Listed > pids.Capacity || pids.Pids.Length != pids.Listed ||
            pids.ReturnedBytes < 8 + 8 * pids.Listed || pids.Pids.Distinct().Count() != pids.Pids.Length ||
            snapshot.Members.Length != pids.Listed || snapshot.Ledger.Length > ProcessAccountingContract.MaxIdentities)
            return AccountingReason.InventoryIncomplete;
        if (before.TotalProcesses != after.TotalProcesses || before.ActiveProcesses != after.ActiveProcesses ||
            before.LimitTerminated != after.LimitTerminated) return AccountingReason.UnstableInventory;
        if (after.ActiveProcesses != pids.Listed) return AccountingReason.InventoryIncomplete;
        if (after.LimitTerminated != 0 || after.TotalProcesses != snapshot.Ledger.Length)
            return AccountingReason.LifetimeAccountingGap;
        if (snapshot.Members.Any(row => row.Identity is null || !row.Retained || !row.MembershipVerified) ||
            !snapshot.Members.Select(row => row.ObservedPid).Order().SequenceEqual(pids.Pids.Order()) ||
            snapshot.Ledger.Any(row => row.Identity is null) ||
            snapshot.Members.Any(row => !snapshot.Ledger.Contains(row)) ||
            snapshot.Ledger.Select(row => row.Identity).Distinct().Count() != snapshot.Ledger.Length)
            return AccountingReason.IdentityMismatch;
        return AccountingReason.None;
    }

    public static AccountingReason RoleFailure(ProcessEvidence row, InertProcessIdentity root,
        InertProcessIdentity owner, string expectedImage, string expectedHash)
    {
        if (row.Identity != root || row.ObservedPid != root.ProcessId || row.Role != ProcessRole.RootHelper)
            return AccountingReason.UnexpectedMember;
        if (!row.Retained || !row.MembershipVerified || row.Reason != AccountingReason.None) return AccountingReason.IdentityMismatch;
        if (row.ImageStatus != ImageEvidenceStatus.PinnedLockedPayload || row.ImagePath != expectedImage || row.Sha256 != expectedHash ||
            row.FileBytes is null or <= 0) return AccountingReason.ImageUnavailable;
        if (row.Relationship != RelationshipStatus.BoundToRetainedOwner || row.ParentIdentity != owner || row.ParentPid != owner.ProcessId)
            return AccountingReason.RelationshipUnresolved;
        return AccountingReason.None;
    }

    public static AccountingReason CoverageFailure(JobSnapshot snapshot, CoverageReceipt coverage)
    {
        if (coverage.Binding != snapshot.Binding || coverage.Sequence != snapshot.Sequence || coverage.Timestamp < snapshot.EndedAt) return AccountingReason.WrongRun;
        if (coverage.OmissionCount != 0 || coverage.Rows.Length != snapshot.Members.Length ||
            coverage.Retained.Length != snapshot.Ledger.Length || coverage.Retained.Length > 4 ||
            coverage.Retained.Distinct().Count() != coverage.Retained.Length ||
            snapshot.Ledger.Any(row => row.Identity is null || !coverage.Retained.Contains(row.Identity))) return AccountingReason.ObserverCoverageMissing;
        foreach (var target in snapshot.Members)
        {
            var rows = coverage.Rows.Where(row => row.Target.ObservedPid == target.ObservedPid).ToArray();
            if (target.Identity is null || rows.Length != 1 || rows[0].Target != target || rows[0].ObservedIdentity != target.Identity ||
                rows[0].ObservedImagePath != target.ImagePath || rows[0].Wait != ProcessWaitState.Alive ||
                rows[0].Timestamp < snapshot.EndedAt || rows[0].Timestamp > coverage.Timestamp || rows[0].ObservedParentPid != target.ParentPid || rows[0].ImageStatus != target.ImageStatus || rows[0].Sha256 != target.Sha256 || rows[0].Reason != AccountingReason.None || !coverage.Retained.Contains(target.Identity))
                return AccountingReason.ObserverCoverageMissing;
        }
        return AccountingReason.None;
    }

    public static AccountingReason Qualify(ProcessAccountingResult? result, InertProcessIdentity root, string image, string hash)
    {
        if (result is null || result.Binding.Schema != ProcessAccountingContract.Schema || !ContainmentCasePolicy.ValidRequest(result.Binding.Request) ||
            result.Binding.Request.RunId == Guid.Empty || result.Binding.JobGeneration == Guid.Empty)
            return AccountingReason.MissingRecord;
        if (result.Initialization is not null || ContainmentCasePolicy.IsInitialization(Enum.Parse<ContainmentCase>(result.Binding.Request.Case))) return AccountingReason.MissingRecord;
        if (result.Binding.Request.Case == "Inspection" && (result.BlockedControl is not null || result.ProtocolControl is not null)) return AccountingReason.WrongRun;
        if (ContainmentCasePolicy.IsDeath(Enum.Parse<ContainmentCase>(result.Binding.Request.Case))) return AccountingReason.MissingRecord;
        if (result.Snapshots.Length < 3 || !InertLaunchContract.Valid(result.Launch, result.Binding, root, image, hash, result.Snapshots[2].StartedAt) ||
            !InertLaunchContract.ValidHistory(result.Launch, result.Snapshots, result.Coverage))
            return AccountingReason.MissingRecord;
        if (result.Status != AccountingStatus.Complete || result.Reason != AccountingReason.None)
            return result.Reason == AccountingReason.None ? AccountingReason.InventoryIncomplete : result.Reason;
        bool tree = result.Binding.Request.Case == "Descendant";
        if (!tree && result.Descendant is not null || tree && (result.BlockedControl is not null || result.ProtocolControl is not null)) return AccountingReason.WrongRun;
        string[] phases = ContainmentCasePolicy.Phases(result.Binding.Request.Case);
        if (result.Snapshots.Length != phases.Length || result.Coverage.Length != phases.Length) return AccountingReason.MissingRecord;
        if (tree && !RetainedTreeContract.ValidHistory(result.Descendant, result.Binding, root, image, hash, result.Snapshots, result.Coverage))
            return AccountingReason.WrongRun;
        for (int index = 0; index < phases.Length; index++)
        {
            var snapshot = result.Snapshots[index]; var coverage = result.Coverage[index];
            if (snapshot.Binding != result.Binding || snapshot.Sequence != index || snapshot.Phase != phases[index] ||
                snapshot.Frequency != result.Snapshots[0].Frequency ||
                (index > 0 && snapshot.StartedAt < result.Coverage[index - 1].Timestamp)) return AccountingReason.WrongRun;
            var failure = SnapshotFailure(snapshot); if (failure != AccountingReason.None) return failure;
            if (index == 0)
            {
                // A freshly owned Job has no prior lifetime, not merely no current members.
                // This applies equally to Inspection and both negative prefixes.
                if (snapshot.Before.TotalProcesses != 0 || snapshot.After.TotalProcesses != 0 ||
                    snapshot.Before.ActiveProcesses != 0 || snapshot.After.ActiveProcesses != 0 ||
                    snapshot.Pids.Assigned != 0 || snapshot.Pids.Listed != 0 || snapshot.Pids.Pids.Length != 0 ||
                    snapshot.Members.Length != 0 || snapshot.Ledger.Length != 0)
                    return AccountingReason.LifetimeAccountingGap;
                if (coverage.Rows.Length != 0 || coverage.Retained.Length != 0 || coverage.OmissionCount != 0)
                    return AccountingReason.ObserverCoverageMissing;
            }
            else if (snapshot.Members.Length != (tree && index >= 4 ? 2 : 1) || snapshot.Ledger.Length != (tree && index >= 4 ? 2 : 1))
                return AccountingReason.UnexpectedMember;
            foreach (var row in snapshot.Ledger)
            { failure = RetainedTreeContract.RoleFailure(row, result.Binding, root, result.Descendant, image, hash, snapshot.StartedAt); if (failure != AccountingReason.None) return failure; }
            failure = CoverageFailure(snapshot, coverage); if (failure != AccountingReason.None) return failure;
        }
        if (result.OwnerExits is not { } owner || result.ObserverTerminal is not { } observer || result.FinalJob is not { } final ||
            result.Release is not { } release) return AccountingReason.MissingRecord;
        if (owner.Binding != result.Binding || observer.Binding != result.Binding || final.Binding != result.Binding || release.Binding != result.Binding)
            return AccountingReason.WrongRun;
        InertProcessIdentity[] expected = tree && RetainedTreeContract.Valid(result.Descendant, result.Binding, root, image, hash, result.Snapshots[4].StartedAt)
            ? [root, result.Descendant!.Leaf] : [root];
        if (tree && expected.Length != 2 || owner.Ledger.Length != expected.Length || observer.OmissionCount != 0 ||
            !owner.Ledger.Select(row => row.Identity).OrderBy(row => row!.ProcessId).SequenceEqual(expected.OrderBy(row => row.ProcessId)) ||
            !ExitedSet(owner.Exits, expected, image, ContainmentCasePolicy.ExitCode(result.Binding.Request.Case)) ||
            !ExitedSet(observer.Exits, expected, image, ContainmentCasePolicy.ExitCode(result.Binding.Request.Case)) ||
            owner.Ledger.Any(row => RetainedTreeContract.RoleFailure(row, result.Binding, root, result.Descendant, image, hash, owner.Timestamp) != AccountingReason.None))
            return AccountingReason.ExitEvidenceMissing;
        foreach (var identity in expected)
        {
            // Both exit queries follow the latest original live evidence for this exact role,
            // including the acknowledged pre-stop inventory and creation/authentication receipt.
            long latest = identity == root ? result.Launch!.BeforeResumeAt : result.Descendant!.ReferencesReleasedAt;
            foreach (var snapshot in result.Snapshots.Where(s => s.Members.Any(row => row.Identity == identity)))
                latest = Math.Max(latest, Math.Max(snapshot.EndedAt, snapshot.Members.Where(row => row.Identity == identity).Max(row => row.Timestamp)));
            foreach (var coverage in result.Coverage.Where(c => c.Retained.Contains(identity)))
                latest = Math.Max(latest, Math.Max(coverage.Timestamp, coverage.Rows.Where(row => row.ObservedIdentity == identity).Max(row => row.Timestamp)));
            latest = Math.Max(latest, owner.Ledger.Single(row => row.Identity == identity).Timestamp);
            if (owner.Exits.Single(row => row.Identity == identity).Timestamp < latest ||
                observer.Exits.Single(row => row.Identity == identity).Timestamp < Math.Max(latest, owner.Timestamp))
                return AccountingReason.ExitEvidenceMissing;
        }
        if (!owner.IpcDrained || !observer.AllProcessReferencesReleased || !final.OwnerProcessReferencesReleased ||
            !final.ObserverProcessReferencesReleased || !release.IpcDrained || !release.ProcessAndThreadReferencesReleased ||
            !release.JobClosed || !release.OtherResourcesClosed) return AccountingReason.ReferencesNotReleased;
        var empty = final.Snapshot;
        if (empty.Binding != result.Binding || empty.Sequence != phases.Length || empty.Kind != InventoryKind.FinalEmptyJob ||
            SnapshotFailure(empty) != AccountingReason.None || empty.Pids.Assigned != 0 || empty.Pids.Listed != 0 ||
            empty.Members.Length != 0 || empty.After.ActiveProcesses != 0 || empty.After.TotalProcesses != expected.Length || empty.Ledger.Length != expected.Length ||
            !empty.Ledger.Select(row => row.Identity).OrderBy(row => row!.ProcessId).SequenceEqual(expected.OrderBy(row => row.ProcessId)) ||
            empty.Ledger.Any(row => RetainedTreeContract.RoleFailure(row, result.Binding, root, result.Descendant, image, hash, empty.StartedAt) != AccountingReason.None) ||
            owner.Timestamp < result.Snapshots[^1].EndedAt || owner.Exits.Any(row => owner.Timestamp < row.Timestamp) ||
            observer.Exits.Any(row => observer.ReleasedAt < row.Timestamp) || observer.Timestamp < observer.ReleasedAt ||
            final.OwnerReferencesReleasedAt < owner.Timestamp || observer.ReleasedAt < owner.Timestamp ||
            final.ObserverReferencesReleasedAt != observer.ReleasedAt || empty.StartedAt < Math.Max(final.OwnerReferencesReleasedAt, observer.Timestamp) ||
            release.Timestamp < empty.EndedAt) return AccountingReason.FinalJobNotProvenEmpty;
        var value = Enum.Parse<ContainmentCase>(result.Binding.Request.Case);
        if (ContainmentCasePolicy.IsBlocked(value) && (result.ProtocolControl is not null || !BlockedControlOracle.Valid(result, root)) ||
            ContainmentCasePolicy.IsProtocol(value) && !RootProtocolOracle.Valid(result, root))
            return AccountingReason.MissingRecord;
        return AccountingReason.None;
    }

    private static bool ExitedSet(ProcessExitEvidence[] rows, InertProcessIdentity[] expected, string image, int exit) =>
        rows.Length == expected.Length && rows.Select(row => row.Identity).Distinct().Count() == expected.Length &&
        expected.All(identity => Exited(rows.Where(row => row.Identity == identity).ToArray(), identity, image, exit));

    private static bool Exited(ProcessExitEvidence[] rows, InertProcessIdentity root, string image, int expectedExit) => rows.Length == 1 && rows[0].Identity == root &&
        rows[0].ImagePath == image && rows[0].Timestamp > 0 &&
        rows[0].Wait == ProcessWaitState.Exited && rows[0].ExitQuerySucceeded && rows[0].ExitCode == expectedExit &&
        rows[0].ExitTime > root.CreationTime && rows[0].Reason == AccountingReason.None && rows[0].NativeError == 0;
}
