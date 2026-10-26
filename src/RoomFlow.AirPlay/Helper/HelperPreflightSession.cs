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

public enum HelperPreflightOutcome { Inspected, Cancelled, DeadlineExceeded, ProtocolRejected, Failed }
public sealed record HelperPreflightResult(HelperPreflightOutcome Outcome, bool Reaped,
    HelperRejectionReason Reason = HelperRejectionReason.None, int NativeError = 0);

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
    private int _reaped;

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
            if (_run is null || !_run.IsCompleted) throw new InvalidOperationException("Wait for preflight to finish.");
            if (_reap is { IsCompleted: false }) return _reap;
            return _reap = ReapCoreAsync();
        }
    }

    private async Task<HelperPreflightResult> RunCoreAsync(CancellationToken caller)
    {
        using var deadline = new CancellationTokenSource(_deadline, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(caller, _stop.Token, deadline.Token);
        await Task.Yield(); // Publish ownership before a synchronous fake/backend can complete.
        HelperPreflightOutcome outcome;
        HelperRejectionReason reason = HelperRejectionReason.None;
        int nativeError = 0;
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
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            outcome = caller.IsCancellationRequested || _stop.IsCancellationRequested
                ? HelperPreflightOutcome.Cancelled : HelperPreflightOutcome.DeadlineExceeded;
        }
        catch (HelperRejectionException error)
        { outcome = HelperPreflightOutcome.ProtocolRejected; reason = error.Reason; nativeError = error.NativeError; }
        catch (EndOfStreamException) { outcome = HelperPreflightOutcome.Failed; reason = HelperRejectionReason.PeerExited; }
        catch (InvalidDataException) { outcome = HelperPreflightOutcome.ProtocolRejected; reason = HelperRejectionReason.InvalidControlFrame; }
        catch (Exception) { outcome = HelperPreflightOutcome.Failed; }
        // Caller cancellation must never suppress termination/reaping.
        bool reaped = await ReapCoreAsync().ConfigureAwait(false);
        return new(outcome, reaped, reason, nativeError);
    }

    private async Task ExchangeAsync(HelperControlPacket request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var pending = _lease.ExchangeAsync(request.Encode(), token);
        _ = ObserveAsync(pending); // A late fault from a cancellation-ignoring backend is observed.
        var response = HelperControlPacket.Decode(await pending.WaitAsync(token).ConfigureAwait(false));
        token.ThrowIfCancellationRequested();
        HelperReplyValidator.Validate(request, response);
    }

    private async Task<bool> ReapCoreAsync()
    {
        if (Volatile.Read(ref _reaped) != 0) return true;
        using var budget = new CancellationTokenSource(_reapDeadline, _time);
        try
        {
            _lease.RequestTermination();
            // An explicit retry must not accumulate parallel waits if the backend
            // ignored cancellation during the previous reap budget.
            if (_treeExit is null || _treeExit.IsCompleted)
                _treeExit = _lease.WaitForTreeExitAsync(budget.Token);
            var pending = _treeExit;
            _ = ObserveAsync(pending);
            await pending.WaitAsync(budget.Token).ConfigureAwait(false);
            _lease.ReleaseHandles();
            _reservation.ConfirmReaped();
            Volatile.Write(ref _reaped, 1);
            return true;
        }
        catch (Exception) { return false; } // Keep the slot quarantined; never report full cleanup.
    }

    private static async Task ObserveAsync(Task task)
    {
        try { await task.ConfigureAwait(false); } catch (Exception) { }
    }
}
