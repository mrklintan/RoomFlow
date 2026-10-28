using System.Runtime.Versioning;
using System.ComponentModel;
using RoomFlow.AirPlay.Helper;

namespace RoomFlow.AirPlay.Containment;

public sealed record ContainmentOwnerResult(string Outcome, bool Reaped, bool DeadlineExpired,
    bool QuarantineObserved, bool ParallelReservationRejected, int KillError, long WorkMilliseconds = 0, long ReapMilliseconds = 0,
    string Stage = "", int NativeError = 0, HelperRejectionReason FailureReason = HelperRejectionReason.None,
    HelperMilestone Milestones = HelperMilestone.None, int? ActualHelperExitCode = null,
    int HelperProcessId = 0, long HelperCreationTime = 0, LaunchFault LaunchFault = LaunchFault.None, ProcessAccountingResult? Accounting = null,
    AccountingRejection? PrimaryAccountingRejection = null, AccountingRejection? SecondaryAccountingRejection = null,
    AccountingReason AccountingFailureReason = AccountingReason.None);

[SupportedOSPlatform("windows")]
public sealed class WindowsContainmentOwner
{
    private readonly HelperOwnershipGate _gate = new();
    private WindowsContainedHelperLease? _lease;
    private HelperOwnershipGate.HelperReservation? _reservation;
    private HelperPreflightSession? _session;

    // Only the separately reviewed inert CLI calls this; the app has no reference to it.
    // Ownership of the pinned payload transfers to the lease until confirmed reap.
    public async Task<ContainmentOwnerResult> RunAsync(PinnedContainmentPackage package, ContainmentCase fault,
        string evidenceDirectory, Action<ContainmentCheckpoint> phase, CancellationToken token, long ownerStartedAt = 0)
    {
        if (!ContainmentCasePolicy.Allowed(fault)) throw new ArgumentException("Case remains held.", nameof(fault));
        _reservation = _gate.Reserve();
        _lease = new WindowsContainedHelperLease(package, fault, phase, ownerStartedAt)
        { ReapFaultEnabled = fault == ContainmentCase.CleanupTimeout };
        try
        {
            _lease.Initialize(evidenceDirectory, token);
            if (fault == ContainmentCase.NoParallel)
            {
                try { _gate.Reserve(); }
                catch (InvalidOperationException) { _lease.NoParallelRejected = true; }
            }
            _session = new HelperPreflightSession(_lease, _reservation, TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(3));
            var result = await _session.RunAsync(_lease.Lifetime).ConfigureAwait(false);
            bool quarantined = !result.Reaped && _gate.IsOccupied;
            bool parallelRejected = _lease.NoParallelRejected;
            if (quarantined)
            {
                try { _gate.Reserve(); }
                catch (InvalidOperationException) { parallelRejected = true; }
            }
            if (fault == ContainmentCase.CleanupTimeout && quarantined)
            {
                _lease.ReapFaultEnabled = false;
                bool reaped = await _session.RetryReapAsync().ConfigureAwait(false);
                return Result("ExplicitReapRetry", reaped, quarantined, parallelRejected, result.Reason, result.NativeError, result.PrimaryAccountingRejection, result.SecondaryAccountingRejection);
            }
            return Result(result.Outcome.ToString(), result.Reaped, quarantined, parallelRejected, result.Reason, result.NativeError, result.PrimaryAccountingRejection, result.SecondaryAccountingRejection);
        }
        catch (Exception error)
        {
            if (ContainmentCasePolicy.IsInitialization(fault))
            {
                var raw = InitializationOracle.FirstUnexpectedWork(error, _lease.WorkAccountingRejection, _lease.InitializationFault);
                var initInitial = raw is null ? new HelperPreflightResult(HelperPreflightOutcome.Failed, false) : HelperPreflightSession.FromAccountingRejection(raw, false);
                try { await _lease.CaptureInitializationPostRejectionAsync().ConfigureAwait(false); }
                catch (ProcessAccountingRejectedException initRejected) { initInitial = HelperPreflightSession.ReconcileWork(initInitial, initRejected.Rejection); }
                catch (Exception) { } // Missing/failed post observation cannot qualify; physical cleanup still runs.
                var initClassified = await HelperPreflightSession.ReapInitializationAsync(_lease, _reservation, initInitial, TimeSpan.FromSeconds(3)).ConfigureAwait(false);
                var initCaptured = initClassified.PrimaryAccountingRejection;
                var intended = _lease.InitializationFault;
                var initReason = initCaptured is not null ? HelperRejectionReason.None : intended?.Reason ?? (error is HelperRejectionException original ? original.Reason : HelperRejectionReason.NativeInitializationFailed);
                int native = initCaptured?.NativeError ?? intended?.NativeError ?? (error is HelperRejectionException initTyped ? initTyped.NativeError : error is Win32Exception initWin32 ? initWin32.NativeErrorCode : 0);
                return Result(initCaptured is null ? "InitializationRejected" : "AccountingRejected", initClassified.Reaped,
                    !initClassified.Reaped && _gate.IsOccupied, false, initReason, native, initCaptured, initClassified.SecondaryAccountingRejection)
                    with { Stage = initCaptured is not null ? "Accounting" + initCaptured.Phase : _lease.Stage };
            }
            string stage = _lease.Stage;
            var accounting = (error as ProcessAccountingRejectedException)?.Rejection;
            int nativeError = error is HelperRejectionException rejected ? rejected.NativeError : error is Win32Exception win32 ? win32.NativeErrorCode : 0;
            var reason = accounting is not null ? HelperRejectionReason.None : error is HelperRejectionException typed ? typed.Reason : HelperRejectionReason.NativeInitializationFailed;
            if (accounting is not null) nativeError = accounting.NativeError;
            _lease.ReapFaultEnabled = false;
            var initial = accounting is not null ? HelperPreflightSession.FromAccountingRejection(accounting, false) :
                new HelperPreflightResult(HelperPreflightOutcome.Failed, false, reason, nativeError);
            var classified = await HelperPreflightSession.ReapInitializationAsync(_lease, _reservation, initial, TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            bool reaped = classified.Reaped;
            var captured = classified.PrimaryAccountingRejection;
            return Result(captured is null ? "InitializationRejected" : "AccountingRejected", reaped, !reaped && _gate.IsOccupied,
                false, classified.Reason, classified.NativeError, captured, classified.SecondaryAccountingRejection)
                with { Stage = captured is null ? stage : "Accounting" + captured.Phase };
        }
    }

    private ContainmentOwnerResult Result(string outcome, bool reaped, bool quarantine, bool parallel,
        HelperRejectionReason reason, int nativeError, AccountingRejection? primary = null, AccountingRejection? secondary = null) => new(outcome, reaped, _lease!.DeadlineExpired,
        quarantine, parallel, _lease.KillError, _lease.WorkMilliseconds, _lease.ReapMilliseconds,
        primary is null ? _lease.Stage : "Accounting" + primary.Phase, nativeError, reason, _lease.Milestones, _lease.ActualExitCode,
        _lease.ProcessId, _lease.ProcessCreationTime, _lease.LaunchFault, _lease.Accounting, primary, secondary, primary?.Reason ?? AccountingReason.None);
}
