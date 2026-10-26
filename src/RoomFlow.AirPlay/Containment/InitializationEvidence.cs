using RoomFlow.AirPlay.Helper;

namespace RoomFlow.AirPlay.Containment;

public enum InitializationSite { UnknownAttributeUpdate, ManagedHandleListGuard, CreateProcess }
public sealed record InitializationStart(AccountingBinding Binding, long ArmedAt, long WorkDueAt);
public sealed record InitializationFault(AccountingBinding Binding, InitializationSite Site, LaunchFault Fault,
    bool FaultInputVerified, int CreationAttempts, bool OperationSucceeded, int NativeError,
    HelperRejectionReason Reason, long StartedAt, long ReturnedAt, bool ProcessInformationAuthenticated);
public sealed record ReturnedProcessCleanup(bool ReturnedBySuccessfulCall, bool NeverResumed,
    InertProcessIdentity? VerifiedIdentity, bool? PrivateJobMembership, bool TerminationAttempted,
    int TerminationError, bool Signalled, int? ExitCode, bool? TerminationSucceeded = null);
public sealed record InitializationTrace(InitializationStart Start, InitializationFault? Fault,
    BlockedControlTrace Stop, bool NoRootReferencesAllocated, ReturnedProcessCleanup? UnexpectedReturnedProcess, string ExitEvidence = "NotApplicable_NoRecordedIdentity");

public static class InitializationOracle
{
    public static HelperRejectionReason IntendedReason(ContainmentCase value) => value switch
    {
        ContainmentCase.AttributeFailure => HelperRejectionReason.UnknownCreationAttributeRejected,
        ContainmentCase.InheritanceFailure => HelperRejectionReason.InvalidInheritedHandleList,
        ContainmentCase.CreateFailure => HelperRejectionReason.MissingWorkingDirectoryRejected,
        ContainmentCase.ContainmentFailure => HelperRejectionReason.JobListRejected,
        _ => HelperRejectionReason.ExpectedFaultNotInstalled
    };
    public static InitializationFault Observe(AccountingBinding binding, ContainmentCase value, InitializationSite site,
        LaunchFault fault, int error, bool success, long started, long returned)
    {
        bool correctCode = value switch
        {
            ContainmentCase.AttributeFailure => site == InitializationSite.UnknownAttributeUpdate && error == 87,
            ContainmentCase.InheritanceFailure => site == InitializationSite.ManagedHandleListGuard && error == 0,
            ContainmentCase.CreateFailure => site == InitializationSite.CreateProcess && error is 3 or 267,
            ContainmentCase.ContainmentFailure => site == InitializationSite.CreateProcess && error is 6 or 87,
            _ => false
        };
        return new(binding, site, fault, true, site == InitializationSite.CreateProcess ? 1 : 0, success, error,
            success ? HelperRejectionReason.ExpectedFaultNotInstalled : correctCode ? IntendedReason(value) : HelperRejectionReason.NativeInitializationFailed,
            started, returned, success && site == InitializationSite.CreateProcess);
    }
    public static AccountingRejection? FirstUnexpectedWork(Exception error, AccountingRejection? latched, InitializationFault? fault) =>
        (error as ProcessAccountingRejectedException)?.Rejection ??
        (RequiresOwnedReturnedCleanup(fault) && error is System.ComponentModel.Win32Exception native
            ? new(AccountingReason.QueryFailed, AccountingStatus.Incomplete, AccountingPhase.Initialization, native.NativeErrorCode) : latched);
    public static bool RequiresOwnedReturnedCleanup(InitializationFault? fault) =>
        fault is { Site: InitializationSite.CreateProcess, OperationSucceeded: true, ProcessInformationAuthenticated: true };
    public static AccountingReason Qualify(ProcessAccountingResult? a)
    {
        if (a is null || !ContainmentCasePolicy.ValidRequest(a.Binding.Request) ||
            !Enum.TryParse<ContainmentCase>(a.Binding.Request.Case, out var value) || !ContainmentCasePolicy.IsInitialization(value) ||
            a.Binding.Schema != ProcessAccountingContract.Schema || a.Binding.JobGeneration == Guid.Empty || a.Binding.Request.RunId == Guid.Empty ||
            a.Initialization is not { } t || t.Fault is not { } fault || a.Launch is not null || a.BlockedControl is not null || a.ProtocolControl is not null ||
            t.Start.Binding != a.Binding || fault.Binding != a.Binding || t.Stop.Binding != a.Binding) return AccountingReason.MissingRecord;
        if (a.Status != AccountingStatus.Complete || a.Reason != AccountingReason.None)
            return a.Reason == AccountingReason.None ? AccountingReason.InventoryIncomplete : a.Reason;
        if (t.ExitEvidence != "NotApplicable_NoRecordedIdentity" || !t.NoRootReferencesAllocated || t.UnexpectedReturnedProcess is not null || fault.ProcessInformationAuthenticated ||
            !fault.FaultInputVerified || fault.OperationSucceeded || fault.Reason != IntendedReason(value) ||
            fault.StartedAt <= 0 || fault.ReturnedAt < fault.StartedAt) return AccountingReason.UnexpectedMember;
        bool expected = value switch
        {
            ContainmentCase.AttributeFailure => fault.Site == InitializationSite.UnknownAttributeUpdate && fault.Fault == LaunchFault.UnknownAttribute && fault.CreationAttempts == 0 && fault.NativeError == 87,
            ContainmentCase.InheritanceFailure => fault.Site == InitializationSite.ManagedHandleListGuard && fault.Fault == LaunchFault.InvalidInheritedHandle && fault.CreationAttempts == 0 && fault.NativeError == 0,
            ContainmentCase.CreateFailure => fault.Site == InitializationSite.CreateProcess && fault.Fault == LaunchFault.MissingWorkingDirectory && fault.CreationAttempts == 1 && fault.NativeError is 3 or 267,
            ContainmentCase.ContainmentFailure => fault.Site == InitializationSite.CreateProcess && fault.Fault == LaunchFault.InvalidJobHandle && fault.CreationAttempts == 1 && fault.NativeError is 6 or 87,
            _ => false
        };
        if (!expected || a.Snapshots.Length != 2 || a.Coverage.Length != 2) return AccountingReason.MissingRecord;
        double frequency = t.Stop.Frequency; long ack = 0;
        for (int i = 0; i < 2; i++)
        {
            var s = a.Snapshots[i]; var c = a.Coverage[i];
            if (s.Binding != a.Binding || c.Binding != a.Binding || s.Sequence != i || c.Sequence != i ||
                s.Phase != (i == 0 ? "baseline" : "post-rejection") || s.Frequency != frequency) return AccountingReason.WrongRun;
            var failure = Empty(s); if (failure != AccountingReason.None) return failure;
            failure = ProcessAccountingOracle.CoverageFailure(s, c); if (failure != AccountingReason.None) return failure;
            if (c.Rows.Length != 0 || c.Retained.Length != 0 || c.OmissionCount != 0) return AccountingReason.ObserverCoverageMissing;
            long elapsed = c.Timestamp - s.EndedAt;
            if (elapsed < 0 || elapsed / frequency > 1) return AccountingReason.AcknowledgementMissing;
            ack += elapsed;
        }
        var stop = t.Stop;
        if (frequency <= 0 || t.Start.ArmedAt <= 0 || stop.ArmedAt != t.Start.ArmedAt || stop.WorkDueAt != t.Start.WorkDueAt ||
            t.Start.WorkDueAt != t.Start.ArmedAt + 20 * frequency || stop.First is not { Trigger: StopTrigger.ExplicitStop } first ||
            stop.TerminationLatch != first.Timestamp || first.Timestamp < a.Coverage[1].Timestamp || first.Timestamp >= stop.WorkDueAt ||
            t.Start.ArmedAt > a.Snapshots[0].StartedAt || fault.StartedAt < a.Coverage[0].Timestamp ||
            a.Snapshots[1].StartedAt < fault.ReturnedAt || stop.IoDrainedAt < first.Timestamp ||
            stop.InspectWriteStartedAt != 0 || stop.InspectWrittenAt != 0 || stop.Helper is not null ||
            stop.CancellationScheduledAt != 0 || stop.CancellationDueAt != 0 || stop.CancellationFiredAt != 0 || stop.CancellationTimerDrainedAt != 0)
            return AccountingReason.MissingRecord;
        if (a.OwnerExits is not { } owner || a.ObserverTerminal is not { } observer || a.FinalJob is not { } final || a.Release is not { } release)
            return AccountingReason.MissingRecord;
        if (owner.Binding != a.Binding || observer.Binding != a.Binding || final.Binding != a.Binding || release.Binding != a.Binding)
            return AccountingReason.WrongRun;
        if (owner.Ledger.Length != 0 || owner.Exits.Length != 0 || observer.Exits.Length != 0 || observer.OmissionCount != 0)
            return AccountingReason.ExitEvidenceMissing;
        if (!owner.IpcDrained || !observer.AllProcessReferencesReleased || !final.OwnerProcessReferencesReleased || !final.ObserverProcessReferencesReleased ||
            !release.IpcDrained || !release.ProcessAndThreadReferencesReleased || !release.JobClosed || !release.OtherResourcesClosed)
            return AccountingReason.ReferencesNotReleased;
        var empty = final.Snapshot; var emptyFailure = Empty(empty); if (emptyFailure != AccountingReason.None) return emptyFailure;
        if (empty.Frequency != frequency || empty.Binding != a.Binding || empty.Sequence != 2 || empty.Phase != "final-empty" || empty.Kind != InventoryKind.FinalEmptyJob ||
            final.Reason != AccountingReason.None || owner.Timestamp < stop.IoDrainedAt || observer.Timestamp < owner.Timestamp ||
            final.OwnerReferencesReleasedAt < owner.Timestamp || observer.ReleasedAt < owner.Timestamp || observer.Timestamp < observer.ReleasedAt || final.ObserverReferencesReleasedAt != observer.ReleasedAt ||
            empty.StartedAt < Math.Max(final.OwnerReferencesReleasedAt, observer.ReleasedAt) || release.Timestamp < empty.EndedAt ||
            (release.Timestamp - first.Timestamp) / frequency > 3 || (observer.Timestamp - owner.Timestamp) / frequency > .5)
            return AccountingReason.FinalJobNotProvenEmpty;
        ack += observer.Timestamp - owner.Timestamp;
        return ack / frequency <= 2 ? AccountingReason.None : AccountingReason.AcknowledgementMissing;
    }
    private static AccountingReason Empty(JobSnapshot s)
    {
        var raw = ProcessAccountingOracle.SnapshotFailure(s); if (raw != AccountingReason.None) return raw;
        return s.Before.TotalProcesses == 0 && s.After.TotalProcesses == 0 && s.Before.ActiveProcesses == 0 && s.After.ActiveProcesses == 0 &&
            s.Pids.Assigned == 0 && s.Pids.Listed == 0 && s.Pids.Pids.Length == 0 && s.Members.Length == 0 && s.Ledger.Length == 0 &&
            s.Before.NativeError == 0 && s.After.NativeError == 0 && s.Pids.NativeError == 0 ? AccountingReason.None : AccountingReason.LifetimeAccountingGap;
    }
    public static bool Expected(ContainmentCase value, ContainmentOwnerResult r)
    {
        if (!ContainmentCasePolicy.IsInitialization(value) || r.Accounting is not { } a || a.Binding.Request.Case != value.ToString() ||
            r.Outcome != "InitializationRejected" || r.HelperProcessId != 0 || r.HelperCreationTime != 0 || r.ActualHelperExitCode is not null ||
            r.Milestones != HelperMilestone.None || r.DeadlineExpired || r.QuarantineObserved ||
            r.PrimaryAccountingRejection is not null || r.SecondaryAccountingRejection is not null || r.AccountingFailureReason != AccountingReason.None ||
            r.FailureReason != IntendedReason(value) || r.ReapMilliseconds is < 0 or > 3000 || r.WorkMilliseconds is < 0 or >= 20000 || Qualify(a) != AccountingReason.None)
            return false;
        return r.LaunchFault == a.Initialization!.Fault!.Fault && r.NativeError == a.Initialization.Fault.NativeError && r.Stage ==
            (value is ContainmentCase.AttributeFailure or ContainmentCase.InheritanceFailure ? "Attributes" : "CreateProcess");
    }
}
