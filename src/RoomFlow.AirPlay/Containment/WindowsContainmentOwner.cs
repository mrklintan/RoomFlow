using System.Runtime.Versioning;
using System.ComponentModel;
using RoomFlow.AirPlay.Helper;

namespace RoomFlow.AirPlay.Containment;

public sealed record ContainmentOwnerResult(string Outcome, bool Reaped, bool DeadlineExpired,
    bool QuarantineObserved, bool ParallelReservationRejected, int KillError, long WorkMilliseconds = 0, long ReapMilliseconds = 0,
    string Stage = "", int NativeError = 0);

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
        string evidenceDirectory, Action<string, int[]> phase, CancellationToken token)
    {
        _reservation = _gate.Reserve();
        _lease = new WindowsContainedHelperLease(package, fault, phase)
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
                return new("ExplicitReapRetry", reaped, _lease.DeadlineExpired, quarantined, parallelRejected, _lease.KillError, _lease.WorkMilliseconds, _lease.ReapMilliseconds, _lease.Stage);
            }
            return new(result.Outcome.ToString(), result.Reaped, _lease.DeadlineExpired, quarantined, parallelRejected, _lease.KillError, _lease.WorkMilliseconds, _lease.ReapMilliseconds, _lease.Stage);
        }
        catch (Exception error)
        {
            string stage = _lease.Stage;
            int nativeError = error is Win32Exception win32 ? win32.NativeErrorCode : 0;
            bool reaped = false;
            try
            {
                _lease.ReapFaultEnabled = false; _lease.RequestTermination();
                using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await _lease.WaitForTreeExitAsync(budget.Token).ConfigureAwait(false);
                _lease.ReleaseHandles(); _reservation.ConfirmReaped(); reaped = true;
            }
            catch (Exception) { } // Keep lease/resources/reservation if exit was not established.
            return new("InitializationRejected", reaped, _lease.DeadlineExpired, !reaped && _gate.IsOccupied, false, _lease.KillError, _lease.WorkMilliseconds, _lease.ReapMilliseconds, stage, nativeError);
        }
    }
}
