using RoomFlow.AirPlay.Containment;
using RoomFlow.AirPlay.Helper;

namespace RoomFlow.Tests;

// Pure producer DTOs and existing shared memory-lease cleanup seams; no native collector/process/Job/mapping.
public sealed partial class ProcessAccountingRegressionTests
{
    [Theory]
    [InlineData(AccountingPhase.BeforeResume)]
    [InlineData(AccountingPhase.PreInspect)]
    public void FailedOwnerImageQueryKeepsItsCauseBeforeIndependentObserverSuccessOrMissingAck(AccountingPhase phase)
    {
        var raw = R06ImageSnapshot(phase); var expected = new AccountingRejection(AccountingReason.ImageUnavailable, AccountingStatus.Incomplete, phase, 5);
        Assert.Equal(expected, ProcessAccountingClassification.Snapshot(raw, phase));
        var recorded = ProcessAccountingClassification.Record(raw, phase);
        Assert.Equal(AccountingStatus.Incomplete, recorded.Status); Assert.Equal(AccountingReason.ImageUnavailable, recorded.Reason);
        Assert.Equal(expected, ProcessAccountingClassification.Snapshot(recorded, phase));
        foreach (var input in new[] { raw, recorded })
        {
            var independentSuccess = R06ImageObserverSuccess(input);
            Assert.Equal(AccountingReason.IdentityMismatch, independentSuccess.Rows[0].Reason);
            Assert.Equal(0, independentSuccess.Rows[0].NativeError);
            Assert.Equal(expected, ProcessAccountingClassification.Work(input, independentSuccess, Root, Image, Hash, phase));
            Assert.Equal(expected, ProcessAccountingClassification.Work(input, null, Root, Image, Hash, phase));
        }
        Assert.NotEqual(AccountingReason.None, ProcessAccountingOracle.SnapshotFailure(recorded));
    }

    [Theory]
    [InlineData(AccountingPhase.BeforeResume, false)]
    [InlineData(AccountingPhase.BeforeResume, true)]
    [InlineData(AccountingPhase.PreInspect, false)]
    [InlineData(AccountingPhase.PreInspect, true)]
    public async Task DerivedOwnerImageFailureSurvivesActualInitOrSupervisorWithIndependentCleanup(AccountingPhase phase, bool cleanupFails)
    {
        var recorded = ProcessAccountingClassification.Record(R06ImageSnapshot(phase), phase);
        var derived = ProcessAccountingClassification.Work(recorded, R06ImageObserverSuccess(recorded), Root, Image, Hash, phase);
        Assert.Equal(new(AccountingReason.ImageUnavailable, AccountingStatus.Incomplete, phase, 5), derived);
        var gate = new HelperOwnershipGate(); var reservation = gate.Reserve();
        var lease = new R06MemoryLease { Work = derived, Final = R06FinalCause(), CleanupFails = cleanupFails };
        HelperPreflightResult result;
        if (phase == AccountingPhase.BeforeResume)
        {
            try { lease.Initialize(); throw new InvalidOperationException("Expected synthetic initialization failure."); }
            catch (ProcessAccountingRejectedException error)
            {
                result = await HelperPreflightSession.ReapInitializationAsync(lease, reservation,
                    HelperPreflightSession.FromAccountingRejection(error.Rejection, false), TimeSpan.FromSeconds(3));
            }
        }
        else result = await new HelperPreflightSession(lease, reservation, TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(3)).RunAsync();
        Assert.Equal(HelperPreflightOutcome.AccountingRejected, result.Outcome);
        Assert.Equal(derived, result.PrimaryAccountingRejection); Assert.Equal(5, result.NativeError);
        Assert.Equal(lease.Final, result.SecondaryAccountingRejection); Assert.Equal(HelperRejectionReason.None, result.Reason);
        Assert.Equal(!cleanupFails, result.Reaped); Assert.Equal(cleanupFails, gate.IsOccupied);
        Assert.Equal(phase == AccountingPhase.BeforeResume ? 0 : 1, lease.Accepted);
        Assert.Equal(cleanupFails ? new[] { "terminate", "exit" } : ["terminate", "exit", "release"], lease.Cleanup);
    }

    [Theory]
    [InlineData("wrong-image")]
    [InlineData("unpinned-image")]
    [InlineData("reason-only")]
    [InlineData("fingerprint-conflict")]
    [InlineData("not-retained")]
    [InlineData("not-member")]
    public void SuccessfulOrUnsupportedImageFactsCannotLendAQueryErrorByDeclaredReasonAlone(string shape)
    {
        var good = R06Snapshot("good"); var row = RootRow();
        row = shape switch
        {
            "wrong-image" => row with { ImagePath = @"C:\synthetic\different.exe", ImageStatus = ImageEvidenceStatus.NotReadUnreviewedImage,
                Sha256 = null, FileBytes = null, NativeError = 5 },
            "unpinned-image" => row with { ImageStatus = ImageEvidenceStatus.NotReadUnreviewedImage, Sha256 = null, FileBytes = null, NativeError = 5 },
            "reason-only" => row with { Reason = AccountingReason.ImageUnavailable, NativeError = 5 },
            "fingerprint-conflict" => R06ImageSnapshot(AccountingPhase.PreInspect).Members[0] with { Sha256 = Hash, FileBytes = 1234 },
            "not-retained" => R06ImageSnapshot(AccountingPhase.PreInspect).Members[0] with { Retained = false },
            _ => R06ImageSnapshot(AccountingPhase.PreInspect).Members[0] with { MembershipVerified = false }
        };
        var input = good with { Members = [row], Ledger = [row] };
        var snapshotCause = ProcessAccountingClassification.Snapshot(input, AccountingPhase.PreInspect);
        Assert.True(snapshotCause is null || snapshotCause.NativeError == 0);
        var workCause = ProcessAccountingClassification.Work(input, Cover(input), Root, Image, Hash, AccountingPhase.PreInspect);
        Assert.NotNull(workCause); Assert.Equal(0, workCause.NativeError);
        Assert.NotEqual(AccountingReason.None, ProcessAccountingOracle.RoleFailure(row, Root, Owner, Image, Hash));
    }

    [Fact]
    public void OwnerImageErrorPrecedesCoverageButKeepsEarlierOwnerQueryPriorityAndNeverInventsACode()
    {
        var phase = AccountingPhase.PreInspect; var raw = R06ImageSnapshot(phase); var denied = R06Denied(raw);
        denied = denied with { Rows = [denied.Rows[0] with { NativeError = 87 }] };
        Assert.Equal(new(AccountingReason.ImageUnavailable, AccountingStatus.Incomplete, phase, 5),
            ProcessAccountingClassification.Work(raw, denied, Root, Image, Hash, phase));
        var beforeFailed = raw with { Before = raw.Before with { Succeeded = false, NativeError = 6 } };
        Assert.Equal(new(AccountingReason.QueryFailed, AccountingStatus.Incomplete, phase, 6),
            ProcessAccountingClassification.Work(beforeFailed, denied, Root, Image, Hash, phase));
        var withoutCode = raw.Members[0] with { NativeError = 0 };
        Assert.Equal(new(AccountingReason.ImageUnavailable, AccountingStatus.Incomplete, phase),
            ProcessAccountingClassification.Snapshot(raw with { Members = [withoutCode], Ledger = [withoutCode] }, phase));
    }

    [Theory]
    [InlineData(999L, 0)]
    [InlineData(1021L, 0)]
    [InlineData(1010L, 5)]
    [InlineData(1015L, 5)]
    [InlineData(1020L, 5)]
    public void OnlyDeniedRowsInsideTheSnapshotToReceiptWindowCanSupplyTheirNativeError(long rowTime, int native)
    {
        var snapshot = R06Snapshot("good") with { StartedAt = 1000, EndedAt = 1010 };
        var denied = R06Denied(snapshot); denied = denied with { Timestamp = 1020, Rows = [denied.Rows[0] with { Timestamp = rowTime }] };
        var expected = new AccountingRejection(AccountingReason.ObserverCoverageMissing, AccountingStatus.Incomplete, AccountingPhase.PreInspect, native);
        Assert.Equal(expected, ProcessAccountingClassification.Coverage(snapshot, denied, AccountingPhase.PreInspect));
        Assert.Equal(expected, ProcessAccountingClassification.Work(snapshot, denied, Root, Image, Hash, AccountingPhase.PreInspect));
        Assert.Equal(AccountingReason.ObserverCoverageMissing, ProcessAccountingOracle.CoverageFailure(snapshot, denied));
    }

    private static JobSnapshot R06ImageSnapshot(AccountingPhase phase)
    {
        var good = R06Snapshot("good", phase);
        var failed = good.Members[0] with { ImagePath = null, ImageStatus = ImageEvidenceStatus.Unavailable, Sha256 = null,
            FileBytes = null, Reason = AccountingReason.ImageUnavailable, NativeError = 5, Timestamp = good.EndedAt };
        return good with { Members = [failed], Ledger = [failed] };
    }
    private static CoverageReceipt R06ImageObserverSuccess(JobSnapshot owner)
    {
        var receipt = Cover(owner); var row = receipt.Rows[0];
        return receipt with { OmissionCount = 1, Rows = [row with { ObservedImagePath = Image, ImageStatus = ImageEvidenceStatus.PinnedLockedPayload,
            Sha256 = Hash, Reason = AccountingReason.IdentityMismatch, NativeError = 0 }] };
    }
}
