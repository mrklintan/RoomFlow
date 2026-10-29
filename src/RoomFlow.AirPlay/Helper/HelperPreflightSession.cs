using RoomFlow.AirPlay.Containment;

namespace RoomFlow.AirPlay.Helper;

// Future OS implementation must own the process AND containing Job, and all methods
// must return promptly without blocking on native initialization or pipe I/O.
// Managed tests supply memory leases. The separate inert containment package implements
// the Windows lease; the app does not instantiate it, and OS qualification is still required.
public interface IContainedHelperLease
{
    int ProcessId { get; }
    Task<ReadOnlyMemory<byte>> ExchangeAsync(ReadOnlyMemory<byte> request, CancellationToken cancellationToken);
    void RequestTermination();
    Task WaitForTreeExitAsync(CancellationToken cancellationToken);
    void ReleaseHandles();
}

public interface IIndependentContainmentBudget
{
    TimeSpan RemainingReapBudget { get; }
    bool ExpectedBlockedStop => false;
}

public enum HelperPreflightOutcome { Inspected, Cancelled, DeadlineExceeded, ProtocolRejected, Failed, AccountingRejected }
public sealed record HelperPreflightResult(HelperPreflightOutcome Outcome, bool Reaped,
    HelperRejectionReason Reason = HelperRejectionReason.None, int NativeError = 0, AccountingRejection? PrimaryAccountingRejection = null, AccountingRejection? SecondaryAccountingRejection = null);

// Single-use parent-side protocol/lifetime seam. Even a successful inspection kills
// and reaps the owned lease. Inspection never grants native permission or engine capability.
public sealed class HelperPreflightSession
{
    private readonly IContainedHelperLease _lease;
    private readonly HelperOwnershipGate.HelperReservation _reservation;
    private readonly TimeProvider _time;
    private readonly TimeSpan _deadline;
    private readonly TimeSpan _reapDeadline;
    private readonly int _processId;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _sync = new();
    private Task<HelperPreflightResult>? _run;
    private Task<bool>? _reap;
    private Task? _treeExit;
    private Task<ReadOnlyMemory<byte>>? _pendingExchange;
    private int _reaped;
    private AccountingRejection? _cleanupAccountingRejection;

    public HelperPreflightSession(IContainedHelperLease lease, HelperOwnershipGate.HelperReservation reservation,
        TimeSpan deadline, TimeSpan reapDeadline, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(lease);
        ArgumentNullException.ThrowIfNull(reservation);
        int processId = lease.ProcessId;
        if (processId <= 0) throw new ArgumentOutOfRangeException(nameof(lease));
        if (deadline <= TimeSpan.Zero || deadline > TimeSpan.FromMinutes(1)) throw new ArgumentOutOfRangeException(nameof(deadline));
        if (reapDeadline <= TimeSpan.Zero || reapDeadline > TimeSpan.FromSeconds(10)) throw new ArgumentOutOfRangeException(nameof(reapDeadline));
        _lease = lease; _processId = processId; _reservation = reservation; _time = timeProvider ?? TimeProvider.System;
        _deadline = deadline; _reapDeadline = reapDeadline;
        reservation.Attach();
    }

    public Task<HelperPreflightResult> RunAsync(CancellationToken cancellationToken = default)
    {
        lock (_sync) return _run ??= RunCoreAsync(cancellationToken);
    }

    // Cancel only this owned operation; never restart or create a replacement helper.
    public void Cancel() => _stop.Cancel();

    public Task<bool> RetryReapAsync()
    {
        lock (_sync)
        {
            if (_lease is IIndependentContainmentBudget) throw new InvalidOperationException("The case permits one first-termination reap budget only.");
            if (_run is null || !_run.IsCompleted) throw new InvalidOperationException("Wait for preflight to finish.");
            if (_reap is { IsCompleted: false }) return _reap;
            return _reap = ReapCoreAsync();
        }
    }

    private async Task<HelperPreflightResult> RunCoreAsync(CancellationToken caller)
    {
        using var deadline = new CancellationTokenSource(_lease is IIndependentContainmentBudget ? Timeout.InfiniteTimeSpan : _deadline, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(caller, _stop.Token, deadline.Token);
        await Task.Yield(); // Publish ownership before a synchronous fake/backend can complete.
        HelperPreflightOutcome outcome;
        HelperRejectionReason reason = HelperRejectionReason.None;
        int nativeError = 0;
        AccountingRejection? accounting = null;
        try
        {
            var token = linked.Token;
            token.ThrowIfCancellationRequested();
            Guid session = Guid.NewGuid();
            await ExchangeAsync(new(session, 1, _processId, HelperControlKind.Hello), token).ConfigureAwait(false);
            await ExchangeAsync(new(session, 2, _processId, HelperControlKind.Inspect), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            outcome = HelperPreflightOutcome.Inspected;
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested || caller.IsCancellationRequested ||
            (_lease is IIndependentContainmentBudget { ExpectedBlockedStop: true }))
        {
            outcome = caller.IsCancellationRequested || _stop.IsCancellationRequested ||
                _lease is IIndependentContainmentBudget { ExpectedBlockedStop: true }
                ? HelperPreflightOutcome.Cancelled : HelperPreflightOutcome.DeadlineExceeded;
        }
        catch (ProcessAccountingRejectedException error)
        { outcome = HelperPreflightOutcome.AccountingRejected; accounting = error.Rejection; nativeError = accounting.NativeError; }
        catch (HelperRejectionException error)
        { outcome = HelperPreflightOutcome.ProtocolRejected; reason = error.Reason; nativeError = error.NativeError; }
        catch (InvalidDataException) { outcome = HelperPreflightOutcome.ProtocolRejected; reason = HelperRejectionReason.InvalidControlFrame; }
        // The owned Job may close the pipe before linked-token callbacks are scheduled.
        // Explicit raw accounting/packet causes above retain priority; the full negative
        // oracle still requires actual installed fault/first-trigger/exit evidence.
        catch (IOException) when (_lease is IIndependentContainmentBudget { ExpectedBlockedStop: true })
        { outcome = HelperPreflightOutcome.Cancelled; }
        catch (ObjectDisposedException) when (_lease is IIndependentContainmentBudget { ExpectedBlockedStop: true })
        { outcome = HelperPreflightOutcome.Cancelled; }
        catch (EndOfStreamException) { outcome = HelperPreflightOutcome.Failed; reason = HelperRejectionReason.PeerExited; }
        catch (Exception) { outcome = HelperPreflightOutcome.Failed; }
        // Caller cancellation must never suppress termination/reaping.
        var primary = ReconcileWork(new(outcome, false, reason, nativeError, accounting), ReadWorkRejection());
        bool reaped = await ReapCoreAsync().ConfigureAwait(false);
        // Cleanup drains pending I/O within the SAME remaining reap budget. Re-read the
        // immutable source and already completed task, never wait for another callback.
        primary = ReconcileWork(primary, ReadWorkRejection());
        return AfterCleanup(primary, reaped,
            (_lease as IProcessAccountingRejectionSource)?.FinalAccountingRejection ?? _cleanupAccountingRejection);
    }

    private async Task ExchangeAsync(HelperControlPacket request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var pending = _lease.ExchangeAsync(request.Encode(), token);
        _pendingExchange = pending;
        _ = ObserveAsync(pending); // A late fault from a cancellation-ignoring backend is observed.
        var response = HelperControlPacket.Decode(await pending.WaitAsync(token).ConfigureAwait(false));
        token.ThrowIfCancellationRequested();
        HelperReplyValidator.Validate(request, response);
    }

    private async Task<bool> ReapCoreAsync()
    {
        if (Volatile.Read(ref _reaped) != 0) return true;
        using var budget = new CancellationTokenSource(_lease is IIndependentContainmentBudget ? Timeout.InfiniteTimeSpan : _reapDeadline, _time);
        try
        {
            _lease.RequestTermination();
            if (_lease is IIndependentContainmentBudget clock)
            {
                var remaining = clock.RemainingReapBudget;
                if (remaining <= TimeSpan.Zero) return false;
                budget.CancelAfter(remaining);
            }
            // An explicit retry must not accumulate parallel waits if the backend
            // ignored cancellation during the previous reap budget.
            if (_treeExit is null || _treeExit.IsCompleted)
                _treeExit = _lease.WaitForTreeExitAsync(budget.Token);
            var pending = _treeExit;
            _ = ObserveAsync(pending);
            await pending.WaitAsync(budget.Token).ConfigureAwait(false);
            _lease.ReleaseHandles();
            budget.Token.ThrowIfCancellationRequested();
            if (_lease is IIndependentContainmentBudget elapsed && elapsed.RemainingReapBudget <= TimeSpan.Zero) return false;
            _reservation.ConfirmReaped();
            Volatile.Write(ref _reaped, 1);
            return true;
        }
        catch (ProcessAccountingRejectedException error) { _cleanupAccountingRejection = error.Rejection; return false; }
        catch (Exception) { return false; } // Keep the slot quarantined; never report full cleanup.
    }

    // Same bounded cleanup seam is used before a supervisor exists and by memory-lease regressions.
    public static async Task<HelperPreflightResult> ReapInitializationAsync(IContainedHelperLease lease,
        HelperOwnershipGate.HelperReservation reservation, HelperPreflightResult primary, TimeSpan reapDeadline)
    {
        if (reapDeadline <= TimeSpan.Zero || reapDeadline > TimeSpan.FromSeconds(3))
            throw new ArgumentOutOfRangeException(nameof(reapDeadline));
        primary = ReconcileWork(primary, (lease as IProcessAccountingRejectionSource)?.WorkAccountingRejection);
        bool reaped = false;
        AccountingRejection? cleanup = null;
        using var budget = new CancellationTokenSource(lease is IIndependentContainmentBudget ? Timeout.InfiniteTimeSpan : reapDeadline);
        try
        {
            lease.RequestTermination();
            if (lease is IIndependentContainmentBudget clock)
            {
                var remaining = clock.RemainingReapBudget;
                if (remaining <= TimeSpan.Zero) return AfterCleanup(ReconcileWork(primary, (lease as IProcessAccountingRejectionSource)?.WorkAccountingRejection), false,
                    (lease as IProcessAccountingRejectionSource)?.FinalAccountingRejection);
                budget.CancelAfter(remaining);
            }
            var pending = lease.WaitForTreeExitAsync(budget.Token);
            _ = ObserveAsync(pending);
            await pending.WaitAsync(budget.Token).ConfigureAwait(false);
            lease.ReleaseHandles(); budget.Token.ThrowIfCancellationRequested();
            if (lease is IIndependentContainmentBudget elapsed && elapsed.RemainingReapBudget <= TimeSpan.Zero) return AfterCleanup(ReconcileWork(primary, (lease as IProcessAccountingRejectionSource)?.WorkAccountingRejection), false,
                    (lease as IProcessAccountingRejectionSource)?.FinalAccountingRejection);
            reservation.ConfirmReaped(); reaped = true;
        }
        catch (ProcessAccountingRejectedException error) { cleanup = error.Rejection; }
        catch (Exception) { } // Retain reservation/resources when physical cleanup is unconfirmed.
        return AfterCleanup(ReconcileWork(primary, (lease as IProcessAccountingRejectionSource)?.WorkAccountingRejection), reaped,
            (lease as IProcessAccountingRejectionSource)?.FinalAccountingRejection ?? cleanup);
    }

    public static HelperPreflightResult FromAccountingRejection(AccountingRejection rejection, bool reaped)
        => new(HelperPreflightOutcome.AccountingRejected, reaped, NativeError: rejection.NativeError, PrimaryAccountingRejection: rejection);

    // Shared by the actual supervisor and initialization seam. A primary packet/native cause is not overwritten.
    public static HelperPreflightResult AfterCleanup(HelperPreflightResult primary, bool reaped, AccountingRejection? final)
    {
        if (final is null) return primary with { Reaped = reaped };
        if (primary.Outcome == HelperPreflightOutcome.Inspected)
            return FromAccountingRejection(final, reaped);
        return primary with { Reaped = reaped, SecondaryAccountingRejection = final == primary.PrimaryAccountingRejection ? null : final };
    }

    private AccountingRejection? ReadWorkRejection() =>
        (_lease as IProcessAccountingRejectionSource)?.WorkAccountingRejection ?? CompletedWorkRejection(_pendingExchange);

    private static AccountingRejection? CompletedWorkRejection(Task? pending) => pending is { IsFaulted: true } &&
        pending.Exception?.InnerExceptions is [ProcessAccountingRejectedException error] ? error.Rejection : null;

    // Cancellation/generic failure is provisional until captured work facts are reconciled.
    // A delivered packet/native cause or an existing primary accounting cause is never replaced.
    public static HelperPreflightResult ReconcileWork(HelperPreflightResult primary, AccountingRejection? work)
    {
        if (work is null || primary.PrimaryAccountingRejection is not null || primary.Reason != HelperRejectionReason.None ||
            primary.NativeError != 0 || primary.Outcome is not (HelperPreflightOutcome.Cancelled or
                HelperPreflightOutcome.DeadlineExceeded or HelperPreflightOutcome.Inspected or HelperPreflightOutcome.Failed))
            return primary;
        return FromAccountingRejection(work, primary.Reaped) with { SecondaryAccountingRejection = primary.SecondaryAccountingRejection };
    }

    private static async Task ObserveAsync(Task task)
    {
        try { await task.ConfigureAwait(false); } catch (Exception) { }
    }
}
