using RoomFlow.AirPlay.Containment;
using RoomFlow.AirPlay.Helper;

namespace RoomFlow.Tests;

// Pure DTO/oracle regressions. No native collector, lease, Job, helper or CLI execution.
public sealed class InitializationClassificationRegressionTests
{
    private static ContainmentOwnerResult WithFault(ContainmentOwnerResult r, InitializationFault fault) => r with
    {
        NativeError = fault.NativeError, FailureReason = fault.Reason,
        Accounting = r.Accounting! with { Initialization = r.Accounting.Initialization! with { Fault = fault } }
    };
    private static ContainmentOwnerResult Attribute(int error)
    {
        var r = InitializationRegressionTests.Good(ContainmentCase.AttributeFailure);
        var a = r.Accounting!; var f = a.Initialization!.Fault!;
        return WithFault(r, InitializationOracle.Observe(a.Binding, ContainmentCase.AttributeFailure,
            f.Site, f.Fault, error, false, f.StartedAt, f.ReturnedAt, f.AttributeInput));
    }

    [Theory]
    [InlineData(50)]
    [InlineData(87)]
    public void UnsupportedKeyAcceptsOnlyNamedRejectionWithPinnedInputAndMeasuredCleanup(int code)
    {
        var r = Attribute(code); var result = InitializationOracle.Assess(r.Accounting);
        Assert.True(result.Qualified); Assert.Equal(InitializationCaseFailure.None, result.CaseFailure);
        Assert.Null(result.WorkFailure); Assert.Null(result.CleanupFailure);
        Assert.Equal(code, r.NativeError); Assert.Equal(code, r.Accounting!.Initialization!.Fault!.NativeError);
        Assert.Equal(HelperRejectionReason.UnknownCreationAttributeRejected, r.FailureReason);
        Assert.True(InitializationOracle.Expected(ContainmentCase.AttributeFailure, r));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(122)]
    [InlineData(267)]
    [InlineData(1234)]
    public void UnrelatedNativeResultRejectsCaseWithoutInventingMemberOrCleanupFailure(int code)
    {
        var r = Attribute(code); var result = InitializationOracle.Assess(r.Accounting);
        Assert.False(result.Qualified);
        Assert.Equal(InitializationCaseFailure.UnexpectedNativeRejection, result.CaseFailure);
        Assert.Null(result.WorkFailure); Assert.Null(result.CleanupFailure);
        Assert.Equal(code, r.NativeError); Assert.Equal(HelperRejectionReason.NativeInitializationFailed, r.FailureReason);
        Assert.False(InitializationOracle.Expected(ContainmentCase.AttributeFailure, r));
        Assert.Null(InitializationOracle.FirstUnexpectedWork(new HelperRejectionException(r.FailureReason, code), null,
            r.Accounting!.Initialization!.Fault));
    }

    [Theory]
    [InlineData(50)]
    [InlineData(87)]
    public void NamedErrorCannotSubstituteForExactInputSiteEnvironmentOrVerifiedGuard(int code)
    {
        var r = Attribute(code); var a = r.Accounting!; var f = a.Initialization!.Fault!; var input = f.AttributeInput!;
        foreach (var bad in new UnsupportedAttributeInput?[] { null, input with { Attribute = 0 }, input with { Flags = 1 },
            input with { ValueBytes = 4 }, input with { InitializedList = false }, input with { MatchesPreparedJobHandle = false },
            input with { ReservedOutputsNull = false } })
        {
            var observed = InitializationOracle.Observe(a.Binding, ContainmentCase.AttributeFailure, f.Site, f.Fault,
                code, false, f.StartedAt, f.ReturnedAt, bad);
            Assert.False(observed.FaultInputVerified);
            Assert.Equal(HelperRejectionReason.NativeInitializationFailed, observed.Reason);
            // Even a forged true flag and intended label must not bypass the raw descriptor check.
            var forged = WithFault(r, observed with { FaultInputVerified = true, Reason = InitializationOracle.IntendedReason(ContainmentCase.AttributeFailure) });
            var result = InitializationOracle.Assess(forged.Accounting);
            Assert.Equal(InitializationCaseFailure.FaultInputMismatch, result.CaseFailure);
            Assert.Null(result.WorkFailure); Assert.Null(result.CleanupFailure); Assert.False(result.Qualified);
        }
        foreach (var bad in new[] { f with { Site = InitializationSite.CreateProcess }, f with { Fault = LaunchFault.InvalidJobHandle },
            f with { FaultInputVerified = false }, f with { CreationAttempts = 1 } })
            Assert.Equal(InitializationCaseFailure.FaultInputMismatch, InitializationOracle.Assess(WithFault(r, bad).Accounting).CaseFailure);
        var foreign = a.Binding with { Request = a.Binding.Request with { WindowsBuild = "Microsoft Windows NT 10.0.99999.0" } };
        var otherBuild = InitializationOracle.Observe(foreign, ContainmentCase.AttributeFailure, f.Site, f.Fault,
            code, false, f.StartedAt, f.ReturnedAt, input);
        Assert.False(otherBuild.FaultInputVerified); Assert.Equal(code, otherBuild.NativeError);
        Assert.Equal(HelperRejectionReason.NativeInitializationFailed, otherBuild.Reason);
    }

    [Fact]
    public void SuccessfulAttributeOperationDoesNotBecomeCleanupFailureOrAuthorizeCreation()
    {
        var r = Attribute(50); var a = r.Accounting!; var f = a.Initialization!.Fault!;
        var success = InitializationOracle.Observe(a.Binding, ContainmentCase.AttributeFailure, f.Site, f.Fault,
            0, true, f.StartedAt, f.ReturnedAt, f.AttributeInput);
        var result = InitializationOracle.Assess(WithFault(r, success).Accounting);
        Assert.Equal(InitializationCaseFailure.UnexpectedSuccess, result.CaseFailure);
        Assert.Null(result.WorkFailure); Assert.Null(result.CleanupFailure); Assert.False(result.Qualified);
        Assert.Equal(0, success.CreationAttempts); Assert.False(success.ProcessInformationAuthenticated);
        Assert.False(InitializationOracle.RequiresOwnedReturnedCleanup(success));
    }

    [Theory]
    [InlineData(50)]
    [InlineData(5)]
    public void LifetimeGapIsReportedIndependentlyOfFaultQualification(int code)
    {
        var a = Attribute(code).Accounting!; var s = a.Snapshots[1];
        var gap = s with { Before = s.Before with { TotalProcesses = 1 }, After = s.After with { TotalProcesses = 1 } };
        var result = InitializationOracle.Assess(a with { Snapshots = [a.Snapshots[0], gap] });
        Assert.Equal(new AccountingRejection(AccountingReason.LifetimeAccountingGap, AccountingStatus.Incomplete,
            AccountingPhase.PostRejection), result.WorkFailure);
        Assert.Null(result.CleanupFailure); Assert.False(result.Qualified);
        Assert.Equal(code == 50 ? InitializationCaseFailure.None : InitializationCaseFailure.UnexpectedNativeRejection, result.CaseFailure);
        var final = a.FinalJob!;
        var finalGap = final.Snapshot with { Before = final.Snapshot.Before with { TotalProcesses = 1 }, After = final.Snapshot.After with { TotalProcesses = 1 } };
        result = InitializationOracle.Assess(a with { FinalJob = final with { Snapshot = finalGap } });
        Assert.Null(result.WorkFailure);
        Assert.Equal(new AccountingRejection(AccountingReason.LifetimeAccountingGap, AccountingStatus.Incomplete,
            AccountingPhase.Final), result.CleanupFailure);
    }

    [Fact]
    public void EarlierQueryAndIndependentLaterCleanupQueryRetainNativeCodesAndPhases()
    {
        var a = Attribute(5).Accounting!; var first = a.Snapshots[0]; var later = a.Snapshots[1]; var final = a.FinalJob!;
        first = first with { Before = first.Before with { Succeeded = false, NativeError = 5 } };
        later = later with { Before = later.Before with { TotalProcesses = 1 }, After = later.After with { TotalProcesses = 1 } };
        final = final with { Snapshot = final.Snapshot with { After = final.Snapshot.After with { Succeeded = false, NativeError = 87 } } };
        var result = InitializationOracle.Assess(a with { Snapshots = [first, later], FinalJob = final });
        Assert.Equal(new AccountingRejection(AccountingReason.QueryFailed, AccountingStatus.Incomplete, AccountingPhase.Baseline, 5), result.WorkFailure);
        Assert.Equal(new AccountingRejection(AccountingReason.QueryFailed, AccountingStatus.Incomplete, AccountingPhase.Final, 87), result.CleanupFailure);
        Assert.Equal(InitializationCaseFailure.UnexpectedNativeRejection, result.CaseFailure);
    }

    [Fact]
    public void IdentityMismatchAndResourceFailureAreNotHiddenByAnUnrelatedFault()
    {
        var a = Attribute(5).Accounting!; var s = a.Snapshots[1];
        var row = new ProcessEvidence(20, null, false, null, ImageEvidenceStatus.Unavailable, null, null,
            null, null, RelationshipStatus.Unavailable, ProcessRole.Unknown, false, s.StartedAt,
            AccountingReason.None, 0);
        var bad = s with { Before = new(true,1,1,0,0), After = new(true,1,1,0,0), Pids = new(true,1,1,4,16,[20],0), Members = [row], Ledger = [row] };
        var result = InitializationOracle.Assess(a with { Snapshots = [a.Snapshots[0],bad], Release = a.Release! with { JobClosed = false } });
        Assert.Equal(AccountingReason.IdentityMismatch, result.WorkFailure!.Reason);
        Assert.Equal(AccountingPhase.PostRejection, result.WorkFailure.Phase);
        Assert.Equal(new AccountingRejection(AccountingReason.ReferencesNotReleased, AccountingStatus.Incomplete,
            AccountingPhase.ResourceRelease), result.CleanupFailure);
    }

    [Fact]
    public void ForeignRecordsCannotLendTheirNativeCodesToThisRun()
    {
        var a = Attribute(5).Accounting!; var s = a.Snapshots[0]; var final = a.FinalJob!;
        var foreign = a.Binding with { JobGeneration = Guid.NewGuid() };
        s = s with { Binding = foreign, Before = s.Before with { Succeeded = false, NativeError = 5 } };
        final = final with { Snapshot = final.Snapshot with { Binding = foreign, Before = final.Snapshot.Before with { Succeeded = false, NativeError = 87 } } };
        var result = InitializationOracle.Assess(a with { Snapshots = [s,a.Snapshots[1]], FinalJob = final });
        Assert.Equal(new AccountingRejection(AccountingReason.WrongRun, AccountingStatus.Incomplete, AccountingPhase.Baseline), result.WorkFailure);
        Assert.Equal(new AccountingRejection(AccountingReason.WrongRun, AccountingStatus.Incomplete, AccountingPhase.Final), result.CleanupFailure);
    }

    [Fact]
    public void ContradictorySuccessfulQueryCannotInventALifetimeIncrementOrBorrowItsError()
    {
        var a = Attribute(5).Accounting!; var s = a.Snapshots[1];
        var result = InitializationOracle.Assess(a with { Snapshots = [a.Snapshots[0], s with { Before = s.Before with { NativeError = 87 } }] });
        Assert.Equal(new AccountingRejection(AccountingReason.InventoryIncomplete, AccountingStatus.Incomplete,
            AccountingPhase.PostRejection), result.WorkFailure);
        Assert.Null(result.CleanupFailure); Assert.False(result.Qualified);
    }

    [Fact]
    public void FrozenVersionSevenPolicyAndAbsentDescriptorCannotAcquireNewAcceptance()
    {
        Assert.Equal(9, ContainmentCasePolicy.ManifestVersion);
        foreach (var value in new[] { ContainmentCase.AttributeFailure, ContainmentCase.InheritanceFailure,
            ContainmentCase.CreateFailure, ContainmentCase.ContainmentFailure })
        {
            var a = InitializationRegressionTests.Good(value).Accounting!;
            Assert.EndsWith(".v2", a.Binding.Request.CasePolicy);
            Assert.False(ContainmentCasePolicy.ValidRequest(a.Binding.Request with { CasePolicy = a.Binding.Request.CasePolicy.Replace(".v2", ".v1", StringComparison.Ordinal) }));
        }
        var r = Attribute(50); var a2 = r.Accounting!; var f = a2.Initialization!.Fault!;
        Assert.False(InitializationOracle.Assess(WithFault(r, f with { AttributeInput = null }).Accounting).Qualified);
        Assert.False(InitializationOracle.Assess(a2 with { Status = AccountingStatus.Fail, Reason = AccountingReason.UnexpectedMember }).Qualified);
        Assert.All(ContainmentCasePolicy.Cases.Take(10), value => Assert.EndsWith(".RootHelperOnly.v1", ContainmentCasePolicy.For(value)));
    }
}
