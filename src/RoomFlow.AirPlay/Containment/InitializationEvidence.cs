using RoomFlow.AirPlay.Helper;

namespace RoomFlow.AirPlay.Containment;

public enum InitializationSite { UnknownAttributeUpdate, ManagedHandleListGuard, CreateProcess }
public sealed record UnsupportedAttributeInput(ulong Attribute, uint Flags, int ValueBytes,
    bool InitializedList, bool MatchesPreparedJobHandle, bool ReservedOutputsNull);
public sealed record InitializationStart(AccountingBinding Binding, long ArmedAt, long WorkDueAt);
public sealed record InitializationFault(AccountingBinding Binding, InitializationSite Site, LaunchFault Fault,
    bool FaultInputVerified, int CreationAttempts, bool OperationSucceeded, int NativeError,
    HelperRejectionReason Reason, long StartedAt, long ReturnedAt, bool ProcessInformationAuthenticated,
    UnsupportedAttributeInput? AttributeInput = null);
public sealed record ReturnedProcessCleanup(bool ReturnedBySuccessfulCall, bool NeverResumed,
    InertProcessIdentity? VerifiedIdentity, bool? PrivateJobMembership, bool TerminationAttempted,
    int TerminationError, bool Signalled, int? ExitCode, bool? TerminationSucceeded = null);
public sealed record InitializationTrace(InitializationStart Start, InitializationFault? Fault,
    BlockedControlTrace Stop, bool NoRootReferencesAllocated, ReturnedProcessCleanup? UnexpectedReturnedProcess,
    string ExitEvidence = "NotApplicable_NoRecordedIdentity");

public enum InitializationCaseFailure
{
    None, MissingRecord, WrongRun, FaultInputMismatch, UnexpectedSuccess, UnexpectedNativeRejection,
    ReturnedProcess, UnexpectedExitEvidence
}
public sealed record InitializationAssessment(InitializationCaseFailure CaseFailure,
    AccountingRejection? WorkFailure, AccountingRejection? CleanupFailure, bool RecordedAccountingComplete)
{
    public bool Qualified => CaseFailure == InitializationCaseFailure.None && WorkFailure is null &&
        CleanupFailure is null && RecordedAccountingComplete;
}

public static class InitializationOracle
{
    // This deliberately invalid key is qualified only for the pinned x64 Windows build/input.
    // ERROR_NOT_SUPPORTED and ERROR_INVALID_PARAMETER both describe rejection of this key;
    // UpdateProcThreadAttribute does not promise one particular error for an unknown key.
    public const string UnsupportedAttributeWindowsBuild = "Microsoft Windows NT 10.0.26200.0";
    public const ulong UnsupportedAttributeKey = 0x7fffffff;
    public static HelperRejectionReason IntendedReason(ContainmentCase value) => value switch
    {
        ContainmentCase.AttributeFailure => HelperRejectionReason.UnknownCreationAttributeRejected,
        ContainmentCase.InheritanceFailure => HelperRejectionReason.InvalidInheritedHandleList,
        ContainmentCase.CreateFailure => HelperRejectionReason.MissingWorkingDirectoryRejected,
        ContainmentCase.ContainmentFailure => HelperRejectionReason.JobListRejected,
        _ => HelperRejectionReason.ExpectedFaultNotInstalled
    };
    private static bool InputMatches(AccountingBinding binding, ContainmentCase value, InitializationSite site,
        LaunchFault fault, UnsupportedAttributeInput? input) => value switch
    {
        ContainmentCase.AttributeFailure => site == InitializationSite.UnknownAttributeUpdate && fault == LaunchFault.UnknownAttribute &&
            binding.Request.WindowsBuild == UnsupportedAttributeWindowsBuild && input is
            { Attribute: UnsupportedAttributeKey, Flags: 0, ValueBytes: 8, InitializedList: true, MatchesPreparedJobHandle: true, ReservedOutputsNull: true },
        ContainmentCase.InheritanceFailure => site == InitializationSite.ManagedHandleListGuard && fault == LaunchFault.InvalidInheritedHandle && input is null,
        ContainmentCase.CreateFailure => site == InitializationSite.CreateProcess && fault == LaunchFault.MissingWorkingDirectory && input is null,
        ContainmentCase.ContainmentFailure => site == InitializationSite.CreateProcess && fault == LaunchFault.InvalidJobHandle && input is null,
        _ => false
    };
    private static bool RejectionMatches(ContainmentCase value, int error) => value switch
    {
        ContainmentCase.AttributeFailure => error is 50 or 87,
        ContainmentCase.InheritanceFailure => error == 0,
        ContainmentCase.CreateFailure => error is 3 or 267,
        ContainmentCase.ContainmentFailure => error is 6 or 87,
        _ => false
    };
    public static InitializationFault Observe(AccountingBinding binding, ContainmentCase value, InitializationSite site,
        LaunchFault fault, int error, bool success, long started, long returned, UnsupportedAttributeInput? input = null)
    {
        bool installed = InputMatches(binding, value, site, fault, input);
        return new(binding, site, fault, installed, site == InitializationSite.CreateProcess ? 1 : 0, success, error,
            success ? HelperRejectionReason.ExpectedFaultNotInstalled : installed && RejectionMatches(value, error)
                ? IntendedReason(value) : HelperRejectionReason.NativeInitializationFailed,
            started, returned, success && site == InitializationSite.CreateProcess, input);
    }
    public static AccountingRejection? FirstUnexpectedWork(Exception error, AccountingRejection? latched, InitializationFault? fault) =>
        (error as ProcessAccountingRejectedException)?.Rejection ??
        (RequiresOwnedReturnedCleanup(fault) && error is System.ComponentModel.Win32Exception native
            ? new(AccountingReason.QueryFailed, AccountingStatus.Incomplete, AccountingPhase.Initialization, native.NativeErrorCode) : latched);
    public static bool RequiresOwnedReturnedCleanup(InitializationFault? fault) =>
        fault is { Site: InitializationSite.CreateProcess, OperationSucceeded: true, ProcessInformationAuthenticated: true };

    // Case semantics never become a member/accounting/cleanup error. Inspect raw work and
    // cleanup independently even when the intended fault was not installed or did not match.
    public static InitializationAssessment Assess(ProcessAccountingResult? a) => new(CaseFailure(a), WorkFailure(a),
        CleanupFailure(a), a is { Status: AccountingStatus.Complete, Reason: AccountingReason.None });

    private static InitializationCaseFailure CaseFailure(ProcessAccountingResult? a)
    {
        if (a?.Initialization is not { } t || t.Fault is not { } fault) return InitializationCaseFailure.MissingRecord;
        if (!ContainmentCasePolicy.ValidRequest(a.Binding.Request) || !Enum.TryParse<ContainmentCase>(a.Binding.Request.Case, out var value) ||
            !ContainmentCasePolicy.IsInitialization(value) || a.Binding.Schema != ProcessAccountingContract.Schema ||
            a.Binding.JobGeneration == Guid.Empty || a.Binding.Request.RunId == Guid.Empty ||
            t.Start.Binding != a.Binding || fault.Binding != a.Binding || t.Stop.Binding != a.Binding ||
            a.Launch is not null || a.BlockedControl is not null || a.ProtocolControl is not null) return InitializationCaseFailure.WrongRun;
        if (fault.OperationSucceeded) return InitializationCaseFailure.UnexpectedSuccess;
        if (!t.NoRootReferencesAllocated || t.UnexpectedReturnedProcess is not null || fault.ProcessInformationAuthenticated)
            return InitializationCaseFailure.ReturnedProcess;
        if (t.ExitEvidence != "NotApplicable_NoRecordedIdentity") return InitializationCaseFailure.UnexpectedExitEvidence;
        if (!fault.FaultInputVerified || !InputMatches(a.Binding, value, fault.Site, fault.Fault, fault.AttributeInput) ||
            fault.CreationAttempts != (value is ContainmentCase.CreateFailure or ContainmentCase.ContainmentFailure ? 1 : 0) ||
            fault.StartedAt <= 0 || fault.ReturnedAt < fault.StartedAt || a.Coverage.Length != 2 || a.Snapshots.Length != 2 ||
            fault.StartedAt < a.Coverage[0].Timestamp || a.Snapshots[1].StartedAt < fault.ReturnedAt)
            return InitializationCaseFailure.FaultInputMismatch;
        return RejectionMatches(value, fault.NativeError) && fault.Reason == IntendedReason(value)
            ? InitializationCaseFailure.None : InitializationCaseFailure.UnexpectedNativeRejection;
    }

    private static AccountingRejection? WorkFailure(ProcessAccountingResult? a)
    {
        if (a is null) return Cause(AccountingReason.MissingRecord, AccountingPhase.Initialization);
        // Inspect every available recorded phase before a missing/fault-semantic guard can hide its raw cause.
        for (int i = 0; i < a.Snapshots.Length; i++)
        {
            var phase = i == 0 ? AccountingPhase.Baseline : AccountingPhase.PostRejection;
            if (a.Snapshots[i].Binding != a.Binding || a.Snapshots[i].Sequence != i)
                return Cause(AccountingReason.WrongRun, phase);
            var failure = EmptyFailure(a.Snapshots[i], phase);
            if (failure is not null) return failure;
            if (i < a.Coverage.Length)
            {
                failure = ProcessAccountingClassification.Coverage(a.Snapshots[i], a.Coverage[i], phase);
                if (failure is not null) return failure;
            }
        }
        if (a.Snapshots.Length != 2 || a.Coverage.Length != 2 || a.Initialization is not { } t)
            return Cause(AccountingReason.MissingRecord, AccountingPhase.PostRejection);
        var stop = t.Stop; double frequency = stop.Frequency;
        for (int i = 0; i < 2; i++)
        {
            var s = a.Snapshots[i]; var c = a.Coverage[i];
            var phase = i == 0 ? AccountingPhase.Baseline : AccountingPhase.PostRejection;
            if (s.Binding != a.Binding || c.Binding != a.Binding || s.Sequence != i || c.Sequence != i ||
                s.Phase != (i == 0 ? "baseline" : "post-rejection") || s.Frequency != frequency)
                return Cause(AccountingReason.WrongRun, phase);
            if (c.Rows.Length != 0 || c.Retained.Length != 0 || c.OmissionCount != 0)
                return Cause(AccountingReason.ObserverCoverageMissing, phase);
            long elapsed = c.Timestamp - s.EndedAt;
            if (elapsed < 0 || elapsed / frequency > 1) return Cause(AccountingReason.AcknowledgementMissing, phase);
        }
        if (frequency <= 0 || t.Start.ArmedAt <= 0 || stop.ArmedAt != t.Start.ArmedAt || stop.WorkDueAt != t.Start.WorkDueAt ||
            t.Start.WorkDueAt != t.Start.ArmedAt + 20 * frequency || stop.First is not { Trigger: StopTrigger.ExplicitStop } first ||
            stop.TerminationLatch != first.Timestamp || first.Timestamp < a.Coverage[1].Timestamp || first.Timestamp >= stop.WorkDueAt ||
            t.Start.ArmedAt > a.Snapshots[0].StartedAt || stop.InspectWriteStartedAt != 0 || stop.InspectWrittenAt != 0 ||
            stop.Helper is not null || stop.CancellationScheduledAt != 0 || stop.CancellationDueAt != 0 ||
            stop.CancellationFiredAt != 0 || stop.CancellationTimerDrainedAt != 0)
            return Cause(AccountingReason.MissingRecord, AccountingPhase.PostRejection);
        return null;
    }

    private static AccountingRejection? CleanupFailure(ProcessAccountingResult? a)
    {
        if (a?.FinalJob is not { } final) return Cause(AccountingReason.MissingRecord, AccountingPhase.Final);
        if (final.Binding != a.Binding || final.Snapshot.Binding != a.Binding)
            return Cause(AccountingReason.WrongRun, AccountingPhase.Final);
        var failure = EmptyFailure(final.Snapshot, AccountingPhase.Final);
        if (failure is not null) return failure;
        if (a.OwnerExits is not { } owner || a.ObserverTerminal is not { } observer || a.Release is not { } release ||
            a.Initialization is not { } t) return Cause(AccountingReason.MissingRecord, AccountingPhase.Final);
        if (owner.Binding != a.Binding || observer.Binding != a.Binding || final.Binding != a.Binding || release.Binding != a.Binding)
            return Cause(AccountingReason.WrongRun, AccountingPhase.Final);
        if (t.UnexpectedReturnedProcess is { } returned && (!returned.ReturnedBySuccessfulCall || !returned.NeverResumed ||
            !returned.TerminationAttempted || returned.TerminationSucceeded != true || returned.TerminationError != 0 ||
            !returned.Signalled || returned.ExitCode is null or 259))
            return Cause(AccountingReason.CleanupNotConfirmed, AccountingPhase.Final, returned.TerminationError);
        if (owner.Ledger.Length != 0 || owner.Exits.Length != 0 || observer.Exits.Length != 0 || observer.OmissionCount != 0)
            return Cause(AccountingReason.ExitEvidenceMissing, AccountingPhase.Final);
        if (!owner.IpcDrained || !observer.AllProcessReferencesReleased || !final.OwnerProcessReferencesReleased || !final.ObserverProcessReferencesReleased ||
            !release.IpcDrained || !release.ProcessAndThreadReferencesReleased || !release.JobClosed || !release.OtherResourcesClosed)
            return Cause(AccountingReason.ReferencesNotReleased, AccountingPhase.ResourceRelease);
        var stop = t.Stop; double frequency = stop.Frequency; var empty = final.Snapshot;
        if (frequency <= 0 || stop.First is not { } first || stop.IoDrainedAt < first.Timestamp ||
            empty.Frequency != frequency || empty.Binding != a.Binding || empty.Sequence != 2 || empty.Phase != "final-empty" ||
            empty.Kind != InventoryKind.FinalEmptyJob || final.Reason != AccountingReason.None ||
            owner.Timestamp < stop.IoDrainedAt || observer.Timestamp < owner.Timestamp ||
            final.OwnerReferencesReleasedAt < owner.Timestamp || observer.ReleasedAt < owner.Timestamp || observer.Timestamp < observer.ReleasedAt ||
            final.ObserverReferencesReleasedAt != observer.ReleasedAt || empty.StartedAt < Math.Max(final.OwnerReferencesReleasedAt, observer.ReleasedAt) ||
            release.Timestamp < empty.EndedAt || (release.Timestamp - first.Timestamp) / frequency > 3)
            return Cause(AccountingReason.FinalJobNotProvenEmpty, AccountingPhase.Final);
        long ack = observer.Timestamp - owner.Timestamp;
        if (ack / frequency > .5) return Cause(AccountingReason.AcknowledgementMissing, AccountingPhase.Final);
        if (a.Coverage.Length == 2 && a.Snapshots.Length == 2)
            for (int i = 0; i < 2; i++) ack += Math.Max(0, a.Coverage[i].Timestamp - a.Snapshots[i].EndedAt);
        return ack / frequency <= 2 ? null : Cause(AccountingReason.AcknowledgementMissing, AccountingPhase.Final);
    }

    private static AccountingRejection? EmptyFailure(JobSnapshot s, AccountingPhase phase)
    {
        var raw = ProcessAccountingClassification.Snapshot(s, phase);
        if (raw is not null) return raw;
        if (s.Before.NativeError != 0 || s.After.NativeError != 0 || s.Pids.NativeError != 0)
            return Cause(AccountingReason.InventoryIncomplete, phase); // Contradictory successful-query record, not a lifetime increment.
        return s.Before.TotalProcesses == 0 && s.After.TotalProcesses == 0 && s.Before.ActiveProcesses == 0 && s.After.ActiveProcesses == 0 &&
            s.Pids.Assigned == 0 && s.Pids.Listed == 0 && s.Pids.Pids.Length == 0 && s.Members.Length == 0 && s.Ledger.Length == 0
                ? null : Cause(AccountingReason.LifetimeAccountingGap, phase);
    }
    private static AccountingRejection Cause(AccountingReason reason, AccountingPhase phase, int nativeError = 0) =>
        new(reason, reason is AccountingReason.UnexpectedMember or AccountingReason.UnknownRole ? AccountingStatus.Fail : AccountingStatus.Incomplete, phase, nativeError);

    public static bool Expected(ContainmentCase value, ContainmentOwnerResult r)
    {
        if (!ContainmentCasePolicy.IsInitialization(value) || r.Accounting is not { } a || a.Binding.Request.Case != value.ToString() ||
            r.Outcome != "InitializationRejected" || r.HelperProcessId != 0 || r.HelperCreationTime != 0 || r.ActualHelperExitCode is not null ||
            r.Milestones != HelperMilestone.None || r.DeadlineExpired || r.QuarantineObserved ||
            r.PrimaryAccountingRejection is not null || r.SecondaryAccountingRejection is not null || r.AccountingFailureReason != AccountingReason.None ||
            r.FailureReason != IntendedReason(value) || r.ReapMilliseconds is < 0 or > 3000 || r.WorkMilliseconds is < 0 or >= 20000 || !Assess(a).Qualified)
            return false;
        return r.LaunchFault == a.Initialization!.Fault!.Fault && r.NativeError == a.Initialization.Fault.NativeError && r.Stage ==
            (value is ContainmentCase.AttributeFailure or ContainmentCase.InheritanceFailure ? "Attributes" : "CreateProcess");
    }
}
