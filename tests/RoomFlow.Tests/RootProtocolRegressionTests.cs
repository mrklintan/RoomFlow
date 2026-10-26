using RoomFlow.AirPlay.Containment;
using RoomFlow.AirPlay.Helper;

namespace RoomFlow.Tests;

// Synthetic records only. No process, native lease, collector, mapping or CLI activation.
public sealed partial class ProcessAccountingRegressionTests
{
    internal static ContainmentOwnerResult RootProtocolOwner(ContainmentCase value)
    {
        var good = Good(); bool peer = ContainmentCasePolicy.IsPeer(value), crash = value == ContainmentCase.ChildCrash;
        var binding = good.Binding with { Request = good.Binding.Request with { Case = value.ToString(), CasePolicy = ContainmentCasePolicy.For(value) } };
        var snapshots = good.Snapshots.Take(crash ? 4 : 3).Select(s => s with { Binding = binding }).ToArray();
        long stop = crash ? 1400 : 1300;
        var entry = new RootFaultEntry(binding, Root, peer ? RootFaultSite.OwnerPipePeer : crash ? RootFaultSite.HelperInspectExit : RootFaultSite.HelperHelloReply,
            stop - 50, stop - 40, true, peer, peer, peer, peer && value != ContainmentCase.PeerPidMismatch, peer && value != ContainmentCase.PeerSessionMismatch);
        var trace = new RootProtocolTrace(binding,
            new(binding, 1000, 100, 20100, crash ? 1340 : 0, crash ? 1345 : 0, 0, 0, 0,
                new(StopTrigger.ExplicitStop, stop), stop, null, stop + 5, 0), peer ? 0 : 1240, peer ? 0 : 1245, entry,
            new(binding, RootProtocolOracle.Reason(value), peer ? "PipePeer" : "Control", stop - 30));
        ProcessExitEvidence exit(long tick) => Exit(tick) with { ExitCode = ContainmentCasePolicy.ExitCode(value.ToString()) };
        var a = good with
        {
            Binding = binding, Snapshots = snapshots, Coverage = snapshots.Select(Cover).ToArray(), Launch = good.Launch! with { Binding = binding },
            ProtocolControl = trace, OwnerExits = new(binding, [RootRow()], [exit(stop + 10)], true, stop + 20),
            ObserverTerminal = new(binding, [exit(stop + 30)], 0, true, stop + 40, stop + 41),
            FinalJob = new(binding, Snapshot(binding, snapshots.Length, "final-empty", final: true) with { StartedAt = stop + 60, EndedAt = stop + 61 },
                true, true, stop + 25, stop + 40, AccountingReason.None), Release = new(binding, true, true, true, true, stop + 80)
        };
        var milestones = HelperMilestone.RootExited | (peer ? HelperMilestone.None :
            HelperMilestone.PeerFactsChecked | HelperMilestone.ClientPrefixRead | HelperMilestone.SidVerified | HelperMilestone.HelloSent) |
            (crash ? HelperMilestone.HelloAccepted | HelperMilestone.InspectSent : HelperMilestone.None);
        return new(crash ? "Failed" : "ProtocolRejected", true, false, false, false, 0, stop - 100, 80, peer ? "PipePeer" : "Control",
            FailureReason: RootProtocolOracle.Reason(value), Milestones: milestones, ActualHelperExitCode: ContainmentCasePolicy.ExitCode(value.ToString()),
            HelperProcessId: 20, HelperCreationTime: 200, Accounting: a);
    }
    public static IEnumerable<object[]> ProtocolCases() => ContainmentCasePolicy.Cases.Where(ContainmentCasePolicy.IsProtocol).Select(v => new object[] { v });
    private static bool AcceptProtocol(ContainmentCase value, ContainmentOwnerResult r) =>
        ContainmentCaseOracle.Expected(value, r, true, false, 1, false, Image, Hash);

    [Theory, MemberData(nameof(ProtocolCases))]
    public void EachAssignedRootFaultHasStrictCompletePositiveControl(ContainmentCase value)
    {
        var r = RootProtocolOwner(value);
        Assert.Equal(AccountingReason.None, Qualify(r.Accounting)); Assert.True(AcceptProtocol(value, r));
        Assert.False(AcceptProtocol(value, r with { Accounting = null }));
        Assert.False(ContainmentCaseOracle.Expected(value, r, true, true, 1, false, Image, Hash));
        Assert.False(ContainmentCaseOracle.Expected(value, r, false, false, 1, false, Image, Hash));
        foreach (var other in ContainmentCasePolicy.Cases.Where(v => v != value))
            Assert.False(ContainmentCaseOracle.Expected(other, r, true, false, 1, false, Image, Hash));
    }

    [Theory, MemberData(nameof(ProtocolCases))]
    public void WrongCauseMilestoneExitOrTimeoutCannotBecomeExpectedFault(ContainmentCase value)
    {
        var r = RootProtocolOwner(value);
        var raw = new AccountingRejection(AccountingReason.ImageUnavailable, AccountingStatus.Incomplete, AccountingPhase.PreInspect, 5);
        foreach (var bad in new[] {
            r with { Outcome = "Cancelled" }, r with { Stage = "Setup" }, r with { DeadlineExpired = true },
            r with { FailureReason = HelperRejectionReason.ExpectedFaultNotInstalled }, r with { NativeError = 5 }, r with { KillError = 5 },
            r with { Reaped = false }, r with { QuarantineObserved = true }, r with { WorkMilliseconds = 20000 }, r with { ReapMilliseconds = 3001 },
            r with { PrimaryAccountingRejection = raw }, r with { SecondaryAccountingRejection = raw },
            r with { Milestones = r.Milestones | HelperMilestone.InspectAccepted }, r with { Milestones = HelperMilestone.None },
            r with { ActualHelperExitCode = value == ContainmentCase.ChildCrash ? 0x504f33 : 17 } })
            Assert.False(AcceptProtocol(value, bad));
    }

    [Theory, MemberData(nameof(ProtocolCases))]
    public void MissingOrContradictoryInstalledFaultOrObservedRejectionRejects(ContainmentCase value)
    {
        var r = RootProtocolOwner(value); var a = r.Accounting!; var p = a.ProtocolControl!; var e = p.Entry!; var o = p.Observation!; var t = p.Stop;
        foreach (var trace in new[] {
            p with { Entry = null }, p with { Observation = null },
            p with { Entry = e with { IntendedMutationVerified = false } }, p with { Entry = e with { Binding = Binding() } },
            p with { Entry = e with { Root = new(20, 201) } }, p with { Entry = e with { InputValidatedAt = 1 } },
            p with { Entry = e with { InstalledAt = t.First!.Timestamp + 1 } },
            p with { Observation = o with { Reason = HelperRejectionReason.NativeInitializationFailed } },
            p with { Observation = o with { Binding = Binding() } }, p with { Observation = o with { Stage = "Setup" } },
            p with { Stop = t with { First = t.First! with { Trigger = StopTrigger.WorkDeadline } } },
            p with { Stop = t with { WorkDueAt = 21000 } }, p with { Stop = t with { TerminationLatch = 0 } },
            p with { Stop = t with { CancellationScheduledAt = 1 } }, p with { Stop = t with { IoDrainedAt = 0 } } })
            Assert.False(AcceptProtocol(value, r with { Accounting = a with { ProtocolControl = trace } }));
        Assert.False(AcceptProtocol(value, r with { Accounting = a with { ProtocolControl = null } }));
    }

    [Theory, MemberData(nameof(ProtocolCases))]
    public void ProtocolNegativeCannotWeakenBaselineLifetimeCoverageExitOrRelease(ContainmentCase value)
    {
        var r = RootProtocolOwner(value); var a = r.Accounting!; var baseline = a.Snapshots[0];
        foreach (var bad in new[] {
            a with { Snapshots = a.Snapshots.Take(2).ToArray() },
            a with { Coverage = a.Coverage.Take(2).ToArray() },
            a with { Snapshots = [baseline with { Ledger = [RootRow()], Before = baseline.Before with { TotalProcesses = 1 }, After = baseline.After with { TotalProcesses = 1 } }, .. a.Snapshots.Skip(1)] },
            a with { Coverage = [a.Coverage[0] with { Retained = [Root] }, .. a.Coverage.Skip(1)] },
            a with { Coverage = [a.Coverage[0], a.Coverage[1] with { OmissionCount = 1 }, .. a.Coverage.Skip(2)] },
            a with { Snapshots = [a.Snapshots[0], a.Snapshots[1] with { Members = [RootRow() with { Role = ProcessRole.Unknown }], Ledger = [RootRow() with { Role = ProcessRole.Unknown }] }, .. a.Snapshots.Skip(2)] },
            a with { Snapshots = [a.Snapshots[0], a.Snapshots[1] with { Members = [RootRow() with { ImagePath = @"C:\unreviewed.exe" }], Ledger = [RootRow() with { ImagePath = @"C:\unreviewed.exe" }] }, .. a.Snapshots.Skip(2)] },
            a with { Snapshots = [a.Snapshots[0] with { Before = a.Snapshots[0].Before with { NativeError = 5 } }, .. a.Snapshots.Skip(1)] },
            a with { OwnerExits = a.OwnerExits! with { Exits = [] } },
            a with { ObserverTerminal = a.ObserverTerminal! with { Exits = [a.ObserverTerminal.Exits[0] with { ExitCode = 99 }] } },
            a with { FinalJob = a.FinalJob! with { OwnerReferencesReleasedAt = 9000 } },
            a with { FinalJob = a.FinalJob! with { Snapshot = a.FinalJob.Snapshot with { Sequence = 6 } } },
            a with { Release = a.Release! with { JobClosed = false } },
            a with { Release = a.Release! with { Timestamp = a.ProtocolControl!.Stop.First!.Timestamp + 3001 } },
            a with { FinalJob = a.FinalJob! with { Snapshot = a.FinalJob.Snapshot with { After = a.FinalJob.Snapshot.After with { TotalProcesses = 2 } } } } })
            Assert.False(AcceptProtocol(value, r with { Accounting = bad }));
    }

    [Theory]
    [InlineData(ContainmentCase.PeerPidMismatch)]
    [InlineData(ContainmentCase.PeerSessionMismatch)]
    public void PeerFaultRequiresActualMatchingLivePeerBeforePerturbingOnlyAssignedExpectation(ContainmentCase value)
    {
        var r = RootProtocolOwner(value); var a = r.Accounting!; var p = a.ProtocolControl!; var e = p.Entry!;
        foreach (var bad in new[] { e with { ActualPeerMatchesRoot = false }, e with { ActualSessionsMatch = false },
            e with { RetainedRootAlive = false }, e with { ExpectedPidMatches = !e.ExpectedPidMatches },
            e with { ExpectedSessionMatches = !e.ExpectedSessionMatches }, e with { Site = RootFaultSite.HelperHelloReply } })
            Assert.False(AcceptProtocol(value, r with { Accounting = a with { ProtocolControl = p with { Entry = bad } } }));
        Assert.False(AcceptProtocol(value, r with { Milestones = r.Milestones | HelperMilestone.HelloSent }));
    }
}
