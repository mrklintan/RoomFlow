using RoomFlow.AirPlay.Containment;
using RoomFlow.AirPlay.Helper;

namespace RoomFlow.Tests;

// Asynchronous managed delivery through the actual supervisor; no native lease/Job/mapping.
public sealed class AccountingDeliveryRegressionTests
{
    private static readonly AccountingRejection Raw = new(AccountingReason.ImageUnavailable, AccountingStatus.Incomplete, AccountingPhase.PreInspect, 5);
    private static readonly AccountingRejection Final = new(AccountingReason.QueryFailed, AccountingStatus.Incomplete, AccountingPhase.Final, 87);

    [Theory]
    [InlineData(false, "latched")]
    [InlineData(true, "latched")]
    [InlineData(false, "after-drain")]
    [InlineData(true, "after-drain")]
    [InlineData(false, "task-only")]
    [InlineData(true, "task-only")]
    public async Task RawCaptureBeforeOuterCancellationSurvivesLateExceptionDelivery(bool expectedStop, string sourceMode)
    {
        using var cancel = new CancellationTokenSource();
        var lease = new LateRawLease(expectedStop, sourceMode);
        var gate = new HelperOwnershipGate();
        var session = new HelperPreflightSession(lease, gate.Reserve(), TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(3));
        var pending = session.RunAsync(cancel.Token);
        await lease.Captured.Task;
        Assert.False(lease.Delivered); cancel.Cancel();
        var result = await pending;
        Assert.Equal(HelperPreflightOutcome.AccountingRejected, result.Outcome);
        Assert.Equal(Raw, result.PrimaryAccountingRejection); Assert.Equal(5, result.NativeError);
        Assert.Equal(HelperRejectionReason.None, result.Reason);
        Assert.Equal(Final, result.SecondaryAccountingRejection);
        Assert.True(result.Reaped); Assert.False(gate.IsOccupied);
        Assert.Equal(new[] { "capture", "terminate", "drain", "release" }, lease.Events);
        Assert.Equal(1, lease.TreeWaits);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.RetryReapAsync());
    }

    [Theory]
    [InlineData(false, "cleanup-fails")]
    [InlineData(true, "cleanup-fails")]
    [InlineData(false, "already-expired")]
    [InlineData(true, "already-expired")]
    [InlineData(false, "release-expiry")]
    [InlineData(true, "release-expiry")]
    public async Task CauseReconciliationDoesNotExtendBudgetOrConfirmUnresolvedOwnership(bool expectedStop, string failure)
    {
        using var cancel = new CancellationTokenSource();
        var lease = new LateRawLease(expectedStop, "latched") { Failure = failure };
        var gate = new HelperOwnershipGate();
        var session = new HelperPreflightSession(lease, gate.Reserve(), TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(3));
        var pending = session.RunAsync(cancel.Token); await lease.Captured.Task; cancel.Cancel();
        var result = await pending;
        Assert.Equal(HelperPreflightOutcome.AccountingRejected, result.Outcome);
        Assert.Equal(Raw, result.PrimaryAccountingRejection); Assert.Equal(5, result.NativeError);
        Assert.False(result.Reaped); Assert.True(gate.IsOccupied);
        Assert.Throws<InvalidOperationException>(() => gate.Reserve());
        Assert.Equal(failure == "already-expired" ? 0 : 1, lease.TreeWaits);
        Assert.Equal(failure == "already-expired" ? null : Final, result.SecondaryAccountingRejection);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.RetryReapAsync());
        // Observe a still pending fake task without extending supervisor cleanup.
        lease.CompletePending();
    }

    [Theory]
    [InlineData("typed-packet")]
    [InlineData("invalid-frame")]
    [InlineData("native-primary")]
    [InlineData("accounting-primary")]
    public async Task DeliveredEarlierCauseIsNotReplacedByWorkPublishedDuringCleanup(string failure)
    {
        var lease = new LateRawLease(true, "after-drain") { ImmediateFailure = failure };
        var result = await new HelperPreflightSession(lease, new HelperOwnershipGate().Reserve(),
            TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(3)).RunAsync();
        Assert.True(result.Reaped); Assert.Equal(Final, result.SecondaryAccountingRejection);
        switch (failure)
        {
            case "typed-packet": Assert.Equal(HelperRejectionReason.ReplyNonceMismatch, result.Reason); Assert.Null(result.PrimaryAccountingRejection); break;
            case "invalid-frame": Assert.Equal(HelperRejectionReason.InvalidControlFrame, result.Reason); Assert.Null(result.PrimaryAccountingRejection); break;
            case "native-primary": Assert.Equal(HelperRejectionReason.NativeInitializationFailed, result.Reason); Assert.Equal(6, result.NativeError); break;
            default: Assert.Equal(AccountingReason.LifetimeAccountingGap, result.PrimaryAccountingRejection!.Reason); Assert.Equal(0, result.NativeError); break;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InitializationReconcilesCapturedWorkBeforeAndAfterBoundedCleanup(bool lateSource)
    {
        var lease = new LateRawLease(false, lateSource ? "after-drain" : "latched");
        var gate = new HelperOwnershipGate();
        var result = await HelperPreflightSession.ReapInitializationAsync(lease, gate.Reserve(),
            new(HelperPreflightOutcome.Cancelled, false), TimeSpan.FromSeconds(3));
        Assert.Equal(Raw, result.PrimaryAccountingRejection); Assert.Equal(Final, result.SecondaryAccountingRejection);
        Assert.Equal(5, result.NativeError); Assert.True(result.Reaped); Assert.False(gate.IsOccupied);
    }

    [Fact]
    public void ReconciliationDoesNotInventWorkOrReplaceAnEarlierAccountingCause()
    {
        var cancelled = new HelperPreflightResult(HelperPreflightOutcome.Cancelled, false);
        Assert.Same(cancelled, HelperPreflightSession.ReconcileWork(cancelled, null));
        var prior = HelperPreflightSession.FromAccountingRejection(Final, false);
        Assert.Same(prior, HelperPreflightSession.ReconcileWork(prior, Raw));
        var native = new HelperPreflightResult(HelperPreflightOutcome.Failed, false, HelperRejectionReason.NativeInitializationFailed, 6);
        Assert.Same(native, HelperPreflightSession.ReconcileWork(native, Raw));
    }

    private sealed class LateRawLease(bool expectedStop, string sourceMode) : IContainedHelperLease,
        IIndependentContainmentBudget, IProcessAccountingRejectionSource
    {
        public int ProcessId => 20;
        public bool ExpectedBlockedStop => expectedStop;
        private bool _released;
        public TimeSpan RemainingReapBudget => Failure == "already-expired" || _released && Failure == "release-expiry"
            ? TimeSpan.Zero : TimeSpan.FromSeconds(3);
        public string? Failure { get; init; }
        public string? ImmediateFailure { get; init; }
        public bool Delivered { get; private set; }
        public AccountingRejection? WorkAccountingRejection => sourceMode == "latched" || sourceMode == "after-drain" && Delivered ? Raw : null;
        public AccountingRejection? FinalAccountingRejection { get; private set; }
        public TaskCompletionSource Captured { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<ReadOnlyMemory<byte>> _pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<string> Events { get; } = [];
        public int TreeWaits { get; private set; }
        public Task<ReadOnlyMemory<byte>> ExchangeAsync(ReadOnlyMemory<byte> bytes, CancellationToken token)
        {
            var packet = HelperControlPacket.Decode(bytes);
            if (packet.Kind == HelperControlKind.Hello) return Task.FromResult<ReadOnlyMemory<byte>>(packet.Encode());
            Events.Add("capture"); Captured.TrySetResult();
            if (ImmediateFailure is not null) throw ImmediateFailure switch
            {
                "typed-packet" => new HelperRejectionException(HelperRejectionReason.ReplyNonceMismatch),
                "invalid-frame" => new InvalidDataException(),
                "native-primary" => new HelperRejectionException(HelperRejectionReason.NativeInitializationFailed, 6),
                _ => new ProcessAccountingRejectedException(new(AccountingReason.LifetimeAccountingGap, AccountingStatus.Incomplete, AccountingPhase.PreInspect))
            };
            return _pending.Task;
        }
        public void RequestTermination() => Events.Add("terminate");
        public void CompletePending() => _pending.TrySetException(new ProcessAccountingRejectedException(Raw));
        public async Task WaitForTreeExitAsync(CancellationToken token)
        {
            TreeWaits++; Events.Add("drain"); CompletePending();
            try { await _pending.Task; } catch (ProcessAccountingRejectedException) { }
            Delivered = true; FinalAccountingRejection = Final;
            if (Failure == "cleanup-fails") throw new IOException("Synthetic physical cleanup failure.");
        }
        public void ReleaseHandles() { Events.Add("release"); _released = true; }
    }
}
