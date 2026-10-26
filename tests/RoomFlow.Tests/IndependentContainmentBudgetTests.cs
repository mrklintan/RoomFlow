using RoomFlow.AirPlay.Containment;
using RoomFlow.AirPlay.Helper;

namespace RoomFlow.Tests;

// All clocks/leases below are memory-only. No native process/Job/mapping/CLI activation.
public sealed class IndependentContainmentBudgetTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExpiredFirstTerminationBudgetNeverStartsAnotherTreeWait(bool initialization)
    {
        var lease = new BudgetLease { Remaining = TimeSpan.Zero };
        var gate = new HelperOwnershipGate(); var reservation = gate.Reserve();
        if (initialization)
        {
            var result = await HelperPreflightSession.ReapInitializationAsync(lease, reservation,
                new(HelperPreflightOutcome.Cancelled, false), TimeSpan.FromSeconds(3));
            Assert.False(result.Reaped);
        }
        else
        {
            var session = new HelperPreflightSession(lease, reservation, TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(3));
            var result = await session.RunAsync(); Assert.False(result.Reaped);
            await Assert.ThrowsAsync<InvalidOperationException>(() => session.RetryReapAsync());
        }
        Assert.Equal(1, lease.TerminationCalls); Assert.Equal(0, lease.TreeWaits);
        Assert.False(lease.Released); Assert.True(gate.IsOccupied);
    }

    [Fact]
    public async Task ExpirationDuringReleaseDoesNotBecomeConfirmedCleanupOrReplacement()
    {
        var lease = new BudgetLease { ExpireAtRelease = true };
        var gate = new HelperOwnershipGate();
        var session = new HelperPreflightSession(lease, gate.Reserve(), TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(3));
        var result = await session.RunAsync();
        Assert.False(result.Reaped); Assert.True(lease.Released); Assert.Equal(1, lease.TreeWaits);
        Assert.Throws<InvalidOperationException>(() => gate.Reserve());
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.RetryReapAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationCannotEraseRawPrimaryOrSeparateFinalAccountingCause(bool cleanupFails)
    {
        var primary = new AccountingRejection(AccountingReason.ImageUnavailable, AccountingStatus.Incomplete, AccountingPhase.PreInspect, 5);
        var secondary = new AccountingRejection(AccountingReason.QueryFailed, AccountingStatus.Incomplete, AccountingPhase.Final, 87);
        var lease = new BudgetLease { Primary = primary, Final = secondary, CleanupFails = cleanupFails };
        var gate = new HelperOwnershipGate();
        var session = new HelperPreflightSession(lease, gate.Reserve(), TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(3));
        var result = await session.RunAsync();
        Assert.Equal(HelperPreflightOutcome.AccountingRejected, result.Outcome);
        Assert.Equal(primary, result.PrimaryAccountingRejection); Assert.Equal(5, result.NativeError);
        Assert.Equal(secondary, result.SecondaryAccountingRejection);
        Assert.Equal(!cleanupFails, result.Reaped); Assert.Equal(cleanupFails, gate.IsOccupied);
        Assert.Equal(1, lease.TerminationCalls); Assert.Equal(1, lease.TreeWaits);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TerminationFailureIsContainedWithoutNewReapInterval(bool initialization)
    {
        var lease = new BudgetLease { TerminationFails = true };
        var gate = new HelperOwnershipGate(); var reservation = gate.Reserve();
        var result = initialization ? await HelperPreflightSession.ReapInitializationAsync(lease, reservation,
            new(HelperPreflightOutcome.Failed, false), TimeSpan.FromSeconds(3)) :
            await new HelperPreflightSession(lease, reservation, TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(3)).RunAsync();
        Assert.False(result.Reaped); Assert.True(gate.IsOccupied); Assert.Equal(0, lease.TreeWaits);
    }

    [Theory]
    [InlineData("pipe")]
    [InlineData("disposed")]
    [InlineData("cancel")]
    [InlineData("packet")]
    [InlineData("accounting")]
    public async Task FirstOwnedStopHandlesPipeTokenRaceButNeverErasesTypedEarlierCause(string error)
    {
        var primary = new AccountingRejection(AccountingReason.QueryFailed, AccountingStatus.Incomplete, AccountingPhase.PreInspect, 5);
        var lease = new BudgetLease { ExpectedStop = true, InspectError = error, Primary = error == "accounting" ? primary : null };
        var session = new HelperPreflightSession(lease, new HelperOwnershipGate().Reserve(), TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(3));
        var result = await session.RunAsync();
        Assert.True(result.Reaped);
        if (error == "packet") Assert.Equal(HelperRejectionReason.InvalidControlFrame, result.Reason);
        else if (error == "accounting") { Assert.Equal(primary, result.PrimaryAccountingRejection); Assert.Equal(5, result.NativeError); }
        else Assert.Equal(HelperPreflightOutcome.Cancelled, result.Outcome);
    }

    private sealed class BudgetLease : IContainedHelperLease, IIndependentContainmentBudget, IProcessAccountingRejectionSource
    {
        public int ProcessId => 20;
        public bool ExpectedStop { get; init; }
        public bool ExpectedBlockedStop => ExpectedStop;
        public string? InspectError { get; init; }
        public TimeSpan Remaining { get; set; } = TimeSpan.FromSeconds(3);
        public TimeSpan RemainingReapBudget => Remaining;
        public bool ExpireAtRelease { get; init; }
        public bool TerminationFails { get; init; }
        public bool CleanupFails { get; init; }
        public AccountingRejection? Primary { get; init; }
        public AccountingRejection? Final { get; init; }
        public AccountingRejection? FinalAccountingRejection { get; private set; }
        public int TerminationCalls { get; private set; }
        public int TreeWaits { get; private set; }
        public bool Released { get; private set; }
        public Task<ReadOnlyMemory<byte>> ExchangeAsync(ReadOnlyMemory<byte> bytes, CancellationToken token)
        {
            var packet = HelperControlPacket.Decode(bytes);
            if (packet.Kind == HelperControlKind.Inspect && Primary is not null) throw new ProcessAccountingRejectedException(Primary);
            if (packet.Kind == HelperControlKind.Inspect && InspectError is not null)
                throw InspectError switch
                {
                    "pipe" => new EndOfStreamException(), "disposed" => new ObjectDisposedException("synthetic"),
                    "cancel" => new OperationCanceledException(), "packet" => new InvalidDataException(),
                    _ => new IOException("Synthetic pipe abort.")
                };
            return Task.FromResult<ReadOnlyMemory<byte>>((packet with
            { Kind = packet.Kind == HelperControlKind.Inspect ? HelperControlKind.Inspected : HelperControlKind.Hello }).Encode());
        }
        public void RequestTermination()
        {
            TerminationCalls++;
            if (TerminationFails) throw new IOException("Synthetic stop failure.");
        }
        public Task WaitForTreeExitAsync(CancellationToken token)
        {
            TreeWaits++; FinalAccountingRejection = Final;
            if (CleanupFails) throw new IOException("Synthetic cleanup failure.");
            return Task.CompletedTask;
        }
        public void ReleaseHandles()
        { Released = true; if (ExpireAtRelease) Remaining = TimeSpan.Zero; }
    }
}
