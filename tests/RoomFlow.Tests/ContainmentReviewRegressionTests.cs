using RoomFlow.AirPlay.Containment;
using RoomFlow.AirPlay.Helper;

namespace RoomFlow.Tests;

public sealed class ContainmentReviewRegressionTests
{
    [Fact]
    [Trait("Evidence", "PureHandshakeOnly")]
    public async Task ClientMustWriteAndServerMustReadBeforeSidCheckAndNonceSend()
    {
        using var wire = new MemoryStream();
        await ClientFirstAdmission.SendAsync(wire, CancellationToken.None);
        long prefixLength = wire.Length; wire.Position = 0;
        var order = new List<string>();
        await ClientFirstAdmission.ReadThenVerifySidAsync(wire, () =>
        {
            Assert.Equal(prefixLength, wire.Position); order.Add("sid-after-read");
        }, CancellationToken.None);
        order.Add("nonce-after-sid");
        await ControlFrame.WriteAsync(wire, new HelperControlPacket(Guid.NewGuid(), 1, 7, HelperControlKind.Hello).Encode(), CancellationToken.None);
        Assert.Equal(["sid-after-read", "nonce-after-sid"], order);
        Assert.True(wire.Length > prefixLength);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("partial")]
    [InlineData("wrong")]
    public async Task MissingOrWrongAdmissionCannotInvokeSidCheckOrExposeNonce(string bad)
    {
        using var valid = new MemoryStream(); await ClientFirstAdmission.SendAsync(valid, CancellationToken.None);
        byte[] bytes = valid.ToArray();
        if (bad == "missing") bytes = [];
        else if (bad == "partial") bytes = bytes[..^1];
        else bytes[0] ^= 0xff;
        using var wire = new MemoryStream(bytes);
        bool sidCalled = false, nonceSent = false;
        async Task Admit()
        {
            await ClientFirstAdmission.ReadThenVerifySidAsync(wire, () => sidCalled = true, CancellationToken.None);
            nonceSent = true;
        }
        var error = await Assert.ThrowsAsync<HelperRejectionException>(Admit);
        Assert.Equal(HelperRejectionReason.AdmissionPrefixInvalid, error.Reason);
        Assert.False(sidCalled); Assert.False(nonceSent);
    }

    [Fact]
    public async Task CorrectPrefixNeverTurnsAnImpersonationErrorIntoSuccess()
    {
        using var wire = new MemoryStream(); await ClientFirstAdmission.SendAsync(wire, CancellationToken.None); wire.Position = 0;
        var error = await Assert.ThrowsAsync<HelperRejectionException>(() => ClientFirstAdmission.ReadThenVerifySidAsync(wire,
            () => throw new HelperRejectionException(HelperRejectionReason.PeerSidUnavailable, 1368), CancellationToken.None));
        Assert.Equal(HelperRejectionReason.PeerSidUnavailable, error.Reason); Assert.Equal(1368, error.NativeError);
    }

    [Fact]
    public void ReviewerChildCrashWrongCauseCounterexampleCannotPass()
    {
        var wrong = new ContainmentOwnerResult("Failed", true, false, false, false, 0, 0, 0,
            Stage: "PipePeer", FailureReason: HelperRejectionReason.PeerSidUnavailable,
            ActualHelperExitCode: 0x504f33, HelperProcessId: 20, HelperCreationTime: 200);
        Assert.False(Accepts(ContainmentCase.ChildCrash, wrong));
        Assert.True(Accepts(ContainmentCase.ChildCrash, Crash()));
    }

    [Theory]
    [InlineData("no-inspect")]
    [InlineData("wrong-exit")]
    [InlineData("unknown-exit")]
    [InlineData("wrong-stage")]
    [InlineData("wrong-reason")]
    [InlineData("no-admission")]
    [InlineData("missing-root-identity")]
    public void ChildCrashRequiresActualInspectExit17AndRetainedIdentity(string changed)
    {
        var r = Crash();
        r = changed switch
        {
            "no-inspect" => r with { Milestones = r.Milestones & ~HelperMilestone.InspectSent },
            "wrong-exit" => r with { ActualHelperExitCode = 0x504f33 },
            "unknown-exit" => r with { ActualHelperExitCode = null },
            "wrong-stage" => r with { Stage = "AdmissionSid" },
            "wrong-reason" => r with { FailureReason = HelperRejectionReason.PeerSidUnavailable },
            "no-admission" => r with { Milestones = r.Milestones & ~HelperMilestone.SidVerified },
            _ => r with { HelperCreationTime = 0 }
        };
        Assert.False(Accepts(ContainmentCase.ChildCrash, r));
    }

    [Theory]
    [InlineData(ContainmentCase.MalformedControl, HelperRejectionReason.InvalidControlFrame)]
    [InlineData(ContainmentCase.WrongNonce, HelperRejectionReason.ReplyNonceMismatch)]
    [InlineData(ContainmentCase.WrongRequest, HelperRejectionReason.ReplyRequestMismatch)]
    [InlineData(ContainmentCase.WrongPid, HelperRejectionReason.ReplyProcessMismatch)]
    public void PacketFaultNeedsItsOwnReasonAfterActualAdmission(ContainmentCase fault, HelperRejectionReason reason)
    {
        var r = ProcessAccountingRegressionTests.RootProtocolOwner(fault);
        Assert.Equal(reason, r.FailureReason);
        Assert.True(Accepts(fault, r));
        Assert.False(Accepts(fault, r with { Stage = "PipePeer", FailureReason = HelperRejectionReason.PeerPidMismatch }));
        Assert.False(Accepts(fault, r with { FailureReason = HelperRejectionReason.PeerSidUnavailable }));
        Assert.False(Accepts(fault, r with { Milestones = HelperMilestone.RootExited }));
    }

    [Theory]
    [InlineData(ContainmentCase.AttributeFailure, "Attributes", LaunchFault.UnknownAttribute, 87)]
    [InlineData(ContainmentCase.CreateFailure, "CreateProcess", LaunchFault.MissingWorkingDirectory, 267)]
    [InlineData(ContainmentCase.ContainmentFailure, "CreateProcess", LaunchFault.InvalidJobHandle, 6)]
    [InlineData(ContainmentCase.NestingFailure, "CreateProcess", LaunchFault.RestrictedHostNesting, 5)]
    public void NativeNegativeOracleRejectsUnrelatedErrorOrFaultBoundary(ContainmentCase fault, string stage, LaunchFault installed, int error)
    {
        var r = new ContainmentOwnerResult("InitializationRejected", true, false, false, false, 0, 0, 0,
            Stage: stage, NativeError: error, LaunchFault: installed, FailureReason: fault switch
            {
                ContainmentCase.AttributeFailure => HelperRejectionReason.UnknownCreationAttributeRejected,
                ContainmentCase.CreateFailure => HelperRejectionReason.MissingWorkingDirectoryRejected,
                ContainmentCase.ContainmentFailure => HelperRejectionReason.JobListRejected,
                _ => HelperRejectionReason.RestrictedNestingRejected
            });
        if (ContainmentCasePolicy.IsInitialization(fault))
        {
            r = InitializationRegressionTests.Good(fault);
            r = r with { NativeError = error, Accounting = r.Accounting! with { Initialization = r.Accounting.Initialization! with { Fault = r.Accounting.Initialization.Fault! with { NativeError = error } } } };
        }
        Assert.True(Accepts(fault, r));
        Assert.False(Accepts(fault, r with { Stage = "PipeAcl" }));
        Assert.False(Accepts(fault, r with { LaunchFault = LaunchFault.None }));
        Assert.False(Accepts(fault, r with { NativeError = 1234 }));
        Assert.False(Accepts(fault, r with { FailureReason = HelperRejectionReason.NativeInitializationFailed }));
    }

    [Fact]
    public void ForcedCleanupOrIncompleteObservationCanNeverRepairAnOracleFailure()
    {
        Assert.False(ContainmentCaseOracle.Expected(ContainmentCase.ChildCrash, Crash(), true, true, 1, true));
        Assert.False(ContainmentCaseOracle.Expected(ContainmentCase.ChildCrash, Crash(), false, false, 1, true));
    }

    [Fact]
    public void ParentDeathRequiresExactLiveSetAndZeroTerminationLatches()
    {
        var phase = Phase(); var before = Live(phase);
        Assert.True(ParentDeathOracle.CanInject(phase, phase.Phase, phase.Owner, 2, before, 10500, 1000, 0, true));
        var solo = phase with { Phase = "before-resume", Children = [phase.Children[0]] };
        Assert.True(ParentDeathOracle.CanInject(solo, solo.Phase, solo.Owner, 1, Live(solo), 10500, 1000, 0, true));
        var after = before.Select(x => x with { State = ProcessWaitState.Exited, Timestamp = 11000 }).ToArray();
        Assert.True(ParentDeathOracle.ConfirmsPostKill(phase, before, after, 10500, 10501, 1000, true, 0, 0, false));
        Assert.False(ParentDeathOracle.ConfirmsPostKill(phase, before, after, 10500, 10600, 1000, true, 0, 0, false));
        Assert.False(ParentDeathOracle.ConfirmsPostKill(phase, before, after, 10500, 10501, 1000, true, 0, 10499, false));
        Assert.False(ParentDeathOracle.ConfirmsPostKill(phase, before, after, 10500, 10501, 1000, true, 0, 0, true));
        Assert.False(ParentDeathOracle.ConfirmsPostKill(phase, before, after.Select(x => x with { Timestamp = 14000 }).ToArray(), 10500, 10501, 1000, true, 0, 0, false));
    }

    [Theory]
    [InlineData("already-dead")]
    [InlineData("failed-wait")]
    [InlineData("missing")]
    [InlineData("wrong-creation")]
    [InlineData("wrong-pid")]
    [InlineData("extra")]
    [InlineData("stale-live-sample")]
    [InlineData("stale-checkpoint")]
    [InlineData("wrong-owner")]
    [InlineData("watchdog-latch")]
    [InlineData("watchdog-phase")]
    [InlineData("deadline-margin")]
    [InlineData("owner-failsafe-margin")]
    [InlineData("unverified-membership")]
    [InlineData("unverified-inheritance")]
    [InlineData("duplicate-pid")]
    [InlineData("owner-not-alive")]
    public void DeadStaleOrMismatchedHandlesCannotAdmitParentKill(string fault)
    {
        var phase = Phase(); var before = Live(phase); long latch = 0;
        switch (fault)
        {
            case "already-dead": before[0] = before[0] with { State = ProcessWaitState.Exited }; break;
            case "failed-wait": before[0] = before[0] with { State = ProcessWaitState.Failed }; break;
            case "missing": before[0] = before[0] with { State = ProcessWaitState.Missing }; break;
            case "wrong-creation": before[0] = before[0] with { Identity = new(20, 999) }; break;
            case "wrong-pid": before[0] = before[0] with { Identity = new(99, 200) }; break;
            case "extra": before = [.. before, before[0]]; break;
            case "stale-live-sample": before[0] = before[0] with { Timestamp = 10400 }; break;
            case "stale-checkpoint": phase = phase with { Timestamp = 9990 }; break;
            case "wrong-owner": phase = phase with { Owner = new(10, 999) }; break;
            case "watchdog-latch": latch = 10499; break;
            case "watchdog-phase": phase = phase with { FirstTerminationAt = 10499 }; break;
            case "deadline-margin": phase = phase with { DeadlineArmedAt = 1 }; break;
            case "unverified-membership": phase = phase with { PreResumeMembershipVerified = false }; break;
            case "unverified-inheritance": phase = phase with { JobOwnerHandleNonInheritable = false }; break;
            case "duplicate-pid": phase = phase with { Children = [new(20, 200), new(20, 201)] }; before = Live(phase); break;
            case "owner-not-alive": break;
            default: phase = phase with { OwnerStartedAt = 1 }; break;
        }
        long now = fault == "deadline-margin" ? 20000 : fault == "owner-failsafe-margin" ? 30000 : 10500;
        if (fault is "deadline-margin" or "owner-failsafe-margin")
        {
            phase = phase with { Timestamp = now - 100, DeadlineArmedAt = fault == "deadline-margin" ? 1 : now - 18000 };
            before = before.Select(x => x with { Timestamp = now - 10 }).ToArray();
        }
        Assert.False(ParentDeathOracle.CanInject(phase, phase.Phase, new(10, 100), 2, before, now, 1000, latch, fault != "owner-not-alive"));
    }

    private const HelperMilestone Admission = HelperMilestone.PeerFactsChecked | HelperMilestone.ClientPrefixRead | HelperMilestone.SidVerified;
    private static ContainmentOwnerResult Crash() => ProcessAccountingRegressionTests.RootProtocolOwner(ContainmentCase.ChildCrash);
    private static bool Accepts(ContainmentCase fault, ContainmentOwnerResult r) => ContainmentCaseOracle.Expected(fault, r, true, false, 1, true,
        @"C:\synthetic\RoomFlow.Containment.exe", new('A', 64));
    private static ContainmentCheckpoint Phase() => new("before-native-permit", new(10, 100), [new(20, 200), new(21, 201)],
        10400, 1000, 0, false, false, 1000, true, true, true);
    private static InertProcessObservation[] Live(ContainmentCheckpoint phase) => phase.Children.Select(i => new InertProcessObservation(i, ProcessWaitState.Alive, 10490)).ToArray();
}
