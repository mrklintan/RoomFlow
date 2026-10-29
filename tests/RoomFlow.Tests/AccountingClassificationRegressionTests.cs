using RoomFlow.AirPlay.Containment;
using RoomFlow.AirPlay.Helper;

namespace RoomFlow.Tests;

// Synthetic producer records plus the real shared supervisor/init-cleanup code. No native collector or process.
public sealed partial class ProcessAccountingRegressionTests
{
    [Theory]
    [InlineData("unstable", AccountingReason.UnstableInventory, 0)]
    [InlineData("lifetime", AccountingReason.LifetimeAccountingGap, 0)]
    [InlineData("before-query", AccountingReason.QueryFailed, 5)]
    [InlineData("pid-query", AccountingReason.QueryFailed, 87)]
    [InlineData("after-query", AccountingReason.QueryFailed, 6)]
    [InlineData("member-query", AccountingReason.QueryFailed, 5)]
    public void CollectorClassifierRecomputesTheSameSpecificCauseFromRawAndRecordedSnapshot(string shape, AccountingReason reason, int native)
    {
        var raw = R06Snapshot(shape); var phase = AccountingPhase.PreInspect;
        var first = ProcessAccountingClassification.Snapshot(raw, phase);
        var recorded = ProcessAccountingClassification.Record(raw, phase);
        var second = ProcessAccountingClassification.Snapshot(recorded, phase);
        var work = ProcessAccountingClassification.Work(recorded, Cover(recorded), Root, Image, Hash, phase);
        Assert.Equal(new(reason, AccountingStatus.Incomplete, phase, native), first);
        Assert.Equal(first, second); Assert.Equal(first, work);
        Assert.Equal(reason, recorded.Reason); Assert.Equal(AccountingStatus.Incomplete, recorded.Status);
        Assert.NotEqual(AccountingReason.None, ProcessAccountingOracle.SnapshotFailure(recorded));
    }

    [Theory]
    [InlineData("unstable", AccountingReason.UnstableInventory, 0)]
    [InlineData("lifetime", AccountingReason.LifetimeAccountingGap, 0)]
    [InlineData("before-query", AccountingReason.QueryFailed, 5)]
    [InlineData("pid-query", AccountingReason.QueryFailed, 87)]
    [InlineData("after-query", AccountingReason.QueryFailed, 6)]
    public async Task DerivedFinalSnapshotCauseSurvivesActualSupervisorCleanupWithoutClaimingInspectionSuccess(string shape, AccountingReason reason, int native)
    {
        var raw = R06Snapshot(shape, AccountingPhase.Final);
        var recorded = ProcessAccountingClassification.Record(raw, AccountingPhase.Final);
        var derived = ProcessAccountingClassification.Snapshot(recorded, AccountingPhase.Final);
        Assert.Equal(new(reason, AccountingStatus.Incomplete, AccountingPhase.Final, native), derived);
        var good = Good();
        Assert.NotEqual(AccountingReason.None, Qualify(good with { FinalJob = good.FinalJob! with { Snapshot = recorded } }));
        var gate = new HelperOwnershipGate(); var lease = new R06MemoryLease { Final = derived };
        var result = await new HelperPreflightSession(lease, gate.Reserve(), TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(3)).RunAsync();
        Assert.Equal(HelperPreflightOutcome.AccountingRejected, result.Outcome); Assert.Equal(derived, result.PrimaryAccountingRejection);
        Assert.Equal(HelperRejectionReason.None, result.Reason); Assert.Equal(native, result.NativeError);
        Assert.True(result.Reaped); Assert.False(gate.IsOccupied); Assert.Null(result.SecondaryAccountingRejection);
        Assert.Equal(2, lease.Accepted); Assert.Equal(["terminate", "exit", "release"], lease.Cleanup);
    }

    [Theory]
    [InlineData("unstable", false)]
    [InlineData("unstable", true)]
    [InlineData("lifetime", false)]
    [InlineData("lifetime", true)]
    [InlineData("before-query", false)]
    [InlineData("before-query", true)]
    [InlineData("observer-query", false)]
    [InlineData("observer-query", true)]
    public async Task ProducerDerivedCauseKeepsPrimaryAndSeparateCleanupThroughTheActualSupervisor(string shape, bool cleanupFails)
    {
        var derived = R06Work(shape, AccountingPhase.PreInspect); Assert.NotNull(derived);
        var cleanup = R06FinalCause(); var lease = new R06MemoryLease { Work = derived, Final = cleanup, CleanupFails = cleanupFails };
        var gate = new HelperOwnershipGate();
        var result = await new HelperPreflightSession(lease, gate.Reserve(), TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(3)).RunAsync();
        Assert.Equal(HelperPreflightOutcome.AccountingRejected, result.Outcome); Assert.Equal(derived, result.PrimaryAccountingRejection);
        Assert.Equal(cleanup, result.SecondaryAccountingRejection); Assert.Equal(derived.NativeError, result.NativeError);
        Assert.Equal(HelperRejectionReason.None, result.Reason); Assert.Equal(!cleanupFails, result.Reaped);
        Assert.Equal(cleanupFails, gate.IsOccupied); Assert.Equal(1, lease.Accepted);
        Assert.Equal(cleanupFails ? new[] { "terminate", "exit" } : ["terminate", "exit", "release"], lease.Cleanup);
    }

    [Theory]
    [InlineData("before-query", AccountingPhase.Baseline, false)]
    [InlineData("unstable", AccountingPhase.AfterCreation, false)]
    [InlineData("lifetime", AccountingPhase.BeforeResume, false)]
    [InlineData("before-query", AccountingPhase.BeforeResume, true)]
    [InlineData("observer-query", AccountingPhase.BeforeResume, false)]
    public async Task ProducerDerivedInitializationCauseSurvivesBeforeASupervisorExists(string shape, AccountingPhase phase, bool cleanupFails)
    {
        var derived = R06Work(shape, phase); Assert.NotNull(derived);
        var lease = new R06MemoryLease { Work = derived, Final = R06FinalCause(), CleanupFails = cleanupFails };
        var gate = new HelperOwnershipGate(); var reservation = gate.Reserve(); HelperPreflightResult result;
        try { lease.Initialize(); throw new InvalidOperationException("Expected synthetic initialization rejection."); }
        catch (ProcessAccountingRejectedException error)
        {
            result = await HelperPreflightSession.ReapInitializationAsync(lease, reservation,
                HelperPreflightSession.FromAccountingRejection(error.Rejection, false), TimeSpan.FromSeconds(3));
        }
        Assert.Equal(derived, result.PrimaryAccountingRejection); Assert.Equal(phase, result.PrimaryAccountingRejection!.Phase);
        Assert.Equal(lease.Final, result.SecondaryAccountingRejection); Assert.Equal(derived.NativeError, result.NativeError);
        Assert.Equal(HelperRejectionReason.None, result.Reason); Assert.Equal(!cleanupFails, result.Reaped);
        Assert.Equal(cleanupFails, gate.IsOccupied); Assert.Equal(0, lease.Accepted);
    }

    [Fact]
    public void FailedObserverCoverageKeepsItsOwnNativeErrorAndOwnerFailureWinsDeterministically()
    {
        var good = R06Snapshot("good"); var denied = R06Denied(good);
        Assert.Equal(new(AccountingReason.ObserverCoverageMissing, AccountingStatus.Incomplete, AccountingPhase.PreInspect, 5),
            ProcessAccountingClassification.Work(good, denied, Root, Image, Hash, AccountingPhase.PreInspect));
        var ownerDenied = good with { Before = good.Before with { Succeeded = false, NativeError = 87 } };
        Assert.Equal(new(AccountingReason.QueryFailed, AccountingStatus.Incomplete, AccountingPhase.PreInspect, 87),
            ProcessAccountingClassification.Work(ownerDenied, denied, Root, Image, Hash, AccountingPhase.PreInspect));
        var unstable = R06Snapshot("unstable");
        Assert.Equal(new(AccountingReason.UnstableInventory, AccountingStatus.Incomplete, AccountingPhase.PreInspect),
            ProcessAccountingClassification.Work(unstable, R06Denied(unstable), Root, Image, Hash, AccountingPhase.PreInspect));
        Assert.Equal(AccountingReason.UnstableInventory,
            ProcessAccountingClassification.Work(unstable, null, Root, Image, Hash, AccountingPhase.PreInspect)!.Reason);
        Assert.Equal(AccountingReason.AcknowledgementMissing,
            ProcessAccountingClassification.Work(good, null, Root, Image, Hash, AccountingPhase.PreInspect)!.Reason);
    }

    [Fact]
    public void NativeErrorsAreNotBorrowedFromSuccessfulQueriesForeignCoverageOrUnrelatedRows()
    {
        var raw = R06Snapshot("good");
        var failedAfter = raw with { Before = raw.Before with { NativeError = 5 }, After = raw.After with { Succeeded = false, NativeError = 6 } };
        Assert.Equal(6, ProcessAccountingClassification.Snapshot(failedAfter, AccountingPhase.PreInspect)!.NativeError);
        var multiple = failedAfter with { Before = raw.Before with { Succeeded = false, NativeError = 5 }, Pids = raw.Pids with { Succeeded = false, NativeError = 87 } };
        Assert.Equal(5, ProcessAccountingClassification.Snapshot(multiple, AccountingPhase.PreInspect)!.NativeError);
        var staleError = R06Snapshot("lifetime") with { Before = raw.Before with { TotalProcesses = 2, NativeError = 5 } };
        Assert.Equal(0, ProcessAccountingClassification.Snapshot(staleError, AccountingPhase.PreInspect)!.NativeError);
        var denied = R06Denied(raw);
        var foreign = denied with { Binding = denied.Binding with { JobGeneration = Guid.NewGuid() } };
        Assert.Equal(new(AccountingReason.WrongRun, AccountingStatus.Incomplete, AccountingPhase.PreInspect),
            ProcessAccountingClassification.Coverage(raw, foreign, AccountingPhase.PreInspect));
        var unrelated = denied with { Rows = [denied.Rows[0] with { Target = RootRow() with { ObservedPid = 999 } }] };
        Assert.Equal(0, ProcessAccountingClassification.Coverage(raw, unrelated, AccountingPhase.PreInspect)!.NativeError);
        var validWithStaleError = Cover(raw) with { Rows = [Cover(raw).Rows[0] with { NativeError = 5 }] };
        Assert.Null(ProcessAccountingClassification.Coverage(raw, validWithStaleError, AccountingPhase.PreInspect));
        var ambiguous = denied with { Rows = [denied.Rows[0], denied.Rows[0] with { NativeError = 87 }] };
        Assert.Equal(0, ProcessAccountingClassification.Coverage(raw, ambiguous, AccountingPhase.PreInspect)!.NativeError);
        var noNativeCode = raw with { Before = raw.Before with { Succeeded = false, NativeError = 0 } };
        Assert.Equal(new(AccountingReason.QueryFailed, AccountingStatus.Incomplete, AccountingPhase.PreInspect),
            ProcessAccountingClassification.Snapshot(noNativeCode, AccountingPhase.PreInspect));
    }

    [Fact]
    public void DiagnosticRecomputeNeverTrustsDeclaredReasonOrWeakensThePositiveOracle()
    {
        var raw = R06Snapshot("good");
        foreach (var declared in new[] { AccountingReason.UnstableInventory, AccountingReason.LifetimeAccountingGap, (AccountingReason)999 })
        {
            var forged = raw with { Status = AccountingStatus.Incomplete, Reason = declared };
            Assert.Equal(AccountingReason.InventoryIncomplete, ProcessAccountingClassification.Snapshot(forged, AccountingPhase.PreInspect)!.Reason);
            Assert.NotEqual(AccountingReason.None, ProcessAccountingOracle.SnapshotFailure(forged));
        }
        var wrongReason = R06Snapshot("lifetime") with { Status = AccountingStatus.Incomplete, Reason = AccountingReason.UnstableInventory };
        Assert.Equal(AccountingReason.LifetimeAccountingGap, ProcessAccountingClassification.Snapshot(wrongReason, AccountingPhase.PreInspect)!.Reason);
        Assert.Null(ProcessAccountingClassification.Work(raw, Cover(raw), Root, Image, Hash, AccountingPhase.PreInspect));
        Assert.Equal(AccountingReason.None, Qualify(Good()));
    }

    private static JobSnapshot R06Snapshot(string shape, AccountingPhase phase = AccountingPhase.PreInspect)
    {
        var good = Good(); int index = phase switch { AccountingPhase.Baseline => 0, AccountingPhase.AfterCreation => 1, AccountingPhase.BeforeResume => 2, _ => 3 };
        var s = phase == AccountingPhase.Final ? good.FinalJob!.Snapshot : good.Snapshots[index];
        return shape switch
        {
            "unstable" => s with { After = s.After with { TotalProcesses = s.After.TotalProcesses + 1 } },
            "lifetime" => s with { Before = s.Before with { TotalProcesses = 2 }, After = s.After with { TotalProcesses = 2 } },
            "before-query" => s with { Before = s.Before with { Succeeded = false, NativeError = 5 } },
            "pid-query" => s with { Pids = s.Pids with { Succeeded = false, NativeError = 87 } },
            "after-query" => s with { After = s.After with { Succeeded = false, NativeError = 6 } },
            "member-query" => s with { Members = [RootRow() with { Identity = null, Retained = false, MembershipVerified = false, Reason = AccountingReason.QueryFailed, NativeError = 5 }] },
            _ => s
        };
    }
    private static CoverageReceipt R06Denied(JobSnapshot s)
    {
        var valid = Cover(s);
        return valid with { Retained = [], OmissionCount = 1, Rows = [valid.Rows[0] with { ObservedIdentity = null, ObservedImagePath = null,
            ImageStatus = ImageEvidenceStatus.Unavailable, Sha256 = null, Wait = ProcessWaitState.Missing, Reason = AccountingReason.ObserverCoverageMissing, NativeError = 5 }] };
    }
    private static AccountingRejection? R06Work(string shape, AccountingPhase phase)
    {
        var recorded = ProcessAccountingClassification.Record(R06Snapshot(shape, phase), phase);
        return ProcessAccountingClassification.Work(recorded, shape == "observer-query" ? R06Denied(recorded) : Cover(recorded), Root, Image, Hash, phase);
    }
    private static AccountingRejection R06FinalCause() => ProcessAccountingClassification.Snapshot(
        ProcessAccountingClassification.Record(R06Snapshot("pid-query", AccountingPhase.Final), AccountingPhase.Final), AccountingPhase.Final)!;

    private sealed class R06MemoryLease : IContainedHelperLease, IProcessAccountingRejectionSource
    {
        public int ProcessId => 20;
        public AccountingRejection? Work { get; init; }
        public AccountingRejection? Final { get; init; }
        public AccountingRejection? FinalAccountingRejection { get; private set; }
        public bool CleanupFails { get; init; }
        public int Accepted { get; private set; }
        public List<string> Cleanup { get; } = [];
        public void Initialize() => throw new ProcessAccountingRejectedException(Work!);
        public Task<ReadOnlyMemory<byte>> ExchangeAsync(ReadOnlyMemory<byte> bytes, CancellationToken token)
        {
            var packet = HelperControlPacket.Decode(bytes);
            if (packet.Kind == HelperControlKind.Inspect && Work is not null) throw new ProcessAccountingRejectedException(Work);
            Accepted++; return Task.FromResult<ReadOnlyMemory<byte>>((packet with { Kind = packet.Kind == HelperControlKind.Inspect ? HelperControlKind.Inspected : HelperControlKind.Hello }).Encode());
        }
        public void RequestTermination() => Cleanup.Add("terminate");
        public Task WaitForTreeExitAsync(CancellationToken token)
        {
            Cleanup.Add("exit"); FinalAccountingRejection = Final;
            if (CleanupFails) throw new IOException("Synthetic physical cleanup could not be confirmed.");
            return Task.CompletedTask;
        }
        public void ReleaseHandles() { Cleanup.Add("release"); }
    }
}
