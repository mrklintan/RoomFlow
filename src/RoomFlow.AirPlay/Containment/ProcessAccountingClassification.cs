namespace RoomFlow.AirPlay.Containment;

// Diagnostic producer seam only. It cannot grant positive qualification or trust a recorded Reason.
public static class ProcessAccountingClassification
{
    public static AccountingRejection? Snapshot(JobSnapshot snapshot, AccountingPhase phase)
    {
        // Deterministic owner-query priority: before, PID list, after, then member PID order.
        // Error codes come only from the failed query selected as the cause, never a neighboring row.
        if (!snapshot.Before.Succeeded) return Cause(AccountingReason.QueryFailed, phase, snapshot.Before.NativeError);
        if (!snapshot.Pids.Succeeded) return Cause(AccountingReason.QueryFailed, phase, snapshot.Pids.NativeError);
        if (!snapshot.After.Succeeded) return Cause(AccountingReason.QueryFailed, phase, snapshot.After.NativeError);
        var failedMember = snapshot.Members.OrderBy(row => row.ObservedPid).FirstOrDefault(row =>
            row.Reason == AccountingReason.QueryFailed && (row.Identity is null || !row.Retained || !row.MembershipVerified));
        if (failedMember is not null) return Cause(AccountingReason.QueryFailed, phase, failedMember.NativeError);

        // Recompute from raw fields, avoiding the oracle's generic early Status guard on a recorded failure.
        // The positive oracle still inspects the original Status and complete inventory without normalization.
        var reason = ProcessAccountingOracle.SnapshotFailure(snapshot with { Status = AccountingStatus.Complete, Reason = AccountingReason.None });
        if (reason != AccountingReason.None) return Cause(reason, phase);
        return snapshot.Status != AccountingStatus.Complete || snapshot.Reason != AccountingReason.None
            ? Cause(AccountingReason.InventoryIncomplete, phase) : null;
    }

    public static JobSnapshot Record(JobSnapshot raw, AccountingPhase phase)
    {
        var rejected = Snapshot(raw, phase);
        return rejected is null ? raw : raw with { Status = rejected.Status, Reason = rejected.Reason };
    }

    public static AccountingRejection? Coverage(JobSnapshot snapshot, CoverageReceipt coverage, AccountingPhase phase)
    {
        var reason = ProcessAccountingOracle.CoverageFailure(snapshot, coverage);
        if (reason == AccountingReason.None) return null;
        // Foreign binding/sequence/time never borrows a native error from that receipt.
        if (reason != AccountingReason.ObserverCoverageMissing) return Cause(reason, phase);
        var denied = coverage.Rows.OrderBy(row => row.Target.ObservedPid).FirstOrDefault(row =>
            snapshot.Members.Contains(row.Target) && row.Reason == AccountingReason.ObserverCoverageMissing &&
            coverage.Rows.Count(candidate => candidate.Target.ObservedPid == row.Target.ObservedPid) == 1 &&
            row.NativeError != 0 && (row.ObservedIdentity is null || row.Wait is ProcessWaitState.Missing or ProcessWaitState.Failed));
        return Cause(reason, phase, denied?.NativeError ?? 0);
    }

    public static AccountingRejection? Work(JobSnapshot snapshot, CoverageReceipt? coverage,
        InertProcessIdentity? root, string image, string hash, AccountingPhase phase)
    {
        // The owner's raw snapshot is produced first; its failure precedes acknowledgement/role failures.
        var failure = Snapshot(snapshot, phase);
        if (failure is not null) return failure;
        if (coverage is null) return Cause(AccountingReason.AcknowledgementMissing, phase);
        failure = Coverage(snapshot, coverage, phase);
        if (failure is not null) return failure;
        foreach (var row in snapshot.Ledger.OrderBy(row => row.ObservedPid))
        {
            var reason = root is null ? AccountingReason.UnexpectedMember :
                ProcessAccountingOracle.RoleFailure(row, root, snapshot.Binding.Owner, image, hash);
            if (reason == AccountingReason.None) continue;
            int error = reason == AccountingReason.ImageUnavailable && row.Reason == AccountingReason.ImageUnavailable &&
                row.ImageStatus == ImageEvidenceStatus.Unavailable ? row.NativeError : 0;
            return Cause(reason, phase, error);
        }
        return null;
    }

    private static AccountingRejection Cause(AccountingReason reason, AccountingPhase phase, int error = 0)
        => new(reason, reason is AccountingReason.UnexpectedMember or AccountingReason.UnknownRole ? AccountingStatus.Fail : AccountingStatus.Incomplete, phase, error);
}
