using RoomFlow.AirPlay.Containment;

namespace RoomFlow.AirPlay.OfflineMf;

// Pure diagnostic seam used by the actual supervisor. Codec outcomes never enter this classifier.
public static class OfflineMfCleanup
{
    public static bool SuccessfulExit(bool measurementsPassed, int? exitCode, bool? jobTerminated, bool? returnedTerminated, long firstStop, long workDue) =>
        measurementsPassed && exitCode == 0 && jobTerminated is null && returnedTerminated is null && firstStop > 0 && firstStop <= workDue;

    public static AccountingRejection? FinalEmpty(JobAccountingQuery before, JobPidQuery pids, JobAccountingQuery after, uint expectedLifetime)
    {
        AccountingRejection Cause(AccountingReason reason, int error = 0) => new(reason, AccountingStatus.Incomplete, AccountingPhase.Final, error);
        if (!before.Succeeded) return Cause(AccountingReason.QueryFailed, before.NativeError);
        if (!pids.Succeeded) return Cause(AccountingReason.QueryFailed, pids.NativeError);
        if (!after.Succeeded) return Cause(AccountingReason.QueryFailed, after.NativeError);
        if (before.NativeError != 0 || pids.NativeError != 0 || after.NativeError != 0) return Cause(AccountingReason.InventoryIncomplete);
        if (before.TotalProcesses != after.TotalProcesses || before.ActiveProcesses != after.ActiveProcesses || before.LimitTerminated != after.LimitTerminated)
            return Cause(AccountingReason.UnstableInventory);
        if (before.TotalProcesses != expectedLifetime || after.TotalProcesses != expectedLifetime || before.LimitTerminated != 0 || after.LimitTerminated != 0)
            return Cause(AccountingReason.LifetimeAccountingGap);
        if (before.ActiveProcesses != 0 || after.ActiveProcesses != 0 || pids.Assigned != 0 || pids.Listed != 0 || pids.Pids.Length != 0 || pids.Capacity != 4 || pids.ReturnedBytes < 8)
            return Cause(AccountingReason.FinalJobNotProvenEmpty);
        return null;
    }
}
