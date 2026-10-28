using RoomFlow.AirPlay.Containment;
using RoomFlow.AirPlay.Helper;

namespace RoomFlow.Tests;

// Synthetic only: no native lease, Job, process, timer, mapping or executable is activated.
public sealed partial class ProcessAccountingRegressionTests
{
    private static ProcessAccountingResult Blocked(string name = "Cancellation")
    {
        var good = Good();
        var binding = good.Binding with { Request = good.Binding.Request with
        { Case = name, CasePolicy = ContainmentCasePolicy.For(Enum.Parse<ContainmentCase>(name)) } };
        var snapshots = good.Snapshots.Take(4).Select(s => s with { Binding = binding }).ToArray();
        long stop = name == "Cancellation" ? 1900 : 20100;
        ProcessExitEvidence exit(long tick) => Exit(tick) with { ExitTime = 400 };
        var trace = new BlockedControlTrace(binding, 1000, 100, 20100, 1350, 1360,
            name == "Cancellation" ? 1370 : 0, name == "Cancellation" ? 1860 : 0,
            name == "Cancellation" ? 1890 : 0,
            new(name == "Cancellation" ? StopTrigger.CancellationInjection : StopTrigger.WorkDeadline, stop), stop,
            new(binding, Root, 1365, 1380, 30000), stop + 5, name == "Cancellation" ? stop + 6 : 0);
        return good with
        {
            Binding = binding, Snapshots = snapshots, Coverage = snapshots.Select(Cover).ToArray(),
            Launch = good.Launch! with { Binding = binding }, BlockedControl = trace,
            OwnerExits = new(binding, [RootRow()], [exit(stop + 10)], true, stop + 20),
            ObserverTerminal = new(binding, [exit(stop + 30)], 0, true, stop + 40, stop + 41),
            FinalJob = new(binding, Snapshot(binding, 4, "final-empty", final: true) with
            { StartedAt = stop + 60, EndedAt = stop + 61 }, true, true, stop + 25, stop + 40, AccountingReason.None),
            Release = new(binding, true, true, true, true, stop + 80)
        };
    }
    private static ContainmentOwnerResult BlockedOwner(ProcessAccountingResult a) => new("Cancelled", true,
        a.Binding.Request.Case == "Deadline", false, false, 0,
        a.BlockedControl!.First!.Timestamp - a.BlockedControl.ArmedAt, 80, "Control",
        Milestones: (HelperMilestone)191, ActualHelperExitCode: 0x504f33, HelperProcessId: 20,
        HelperCreationTime: 200, Accounting: a);
    private static bool ExpectedBlocked(ProcessAccountingResult a, ContainmentOwnerResult? owner = null) =>
        ContainmentCaseOracle.Expected(Enum.Parse<ContainmentCase>(a.Binding.Request.Case), owner ?? BlockedOwner(a),
            true, false, 1, false, Image, Hash);

    [Theory]
    [InlineData("Cancellation")]
    [InlineData("Deadline")]
    public void ExactFourPhaseBlockedTraceAndFinalFourQualify(string name)
    {
        var a = Blocked(name);
        Assert.Equal(AccountingReason.None, Qualify(a));
        Assert.True(ExpectedBlocked(a));
        Assert.False(ContainmentCaseOracle.Expected(ContainmentCase.Inspection, BlockedOwner(a), true, false, 1, false, Image, Hash));
    }

    [Theory]
    [InlineData("missing-accounting")]
    [InlineData("accepted-inspect")]
    [InlineData("wrong-outcome")]
    [InlineData("wrong-deadline")]
    [InlineData("protocol-cause")]
    [InlineData("native-error")]
    [InlineData("kill-error")]
    [InlineData("not-reaped")]
    [InlineData("quarantine")]
    [InlineData("primary-accounting")]
    [InlineData("secondary-accounting")]
    [InlineData("wrong-exit")]
    [InlineData("work-reset")]
    [InlineData("reap-overrun")]
    [InlineData("missing-inspect")]
    public void ExpectedFaultCannotExcuseOtherOwnerFailure(string change)
    {
        var a = Blocked(); var r = BlockedOwner(a);
        var rejection = new AccountingRejection(AccountingReason.QueryFailed, AccountingStatus.Incomplete, AccountingPhase.PreInspect, 5);
        r = change switch
        {
            "missing-accounting" => r with { Accounting = null },
            "accepted-inspect" => r with { Milestones = r.Milestones | HelperMilestone.InspectAccepted },
            "wrong-outcome" => r with { Outcome = "Failed" },
            "wrong-deadline" => r with { DeadlineExpired = true },
            "protocol-cause" => r with { FailureReason = HelperRejectionReason.PeerExited },
            "native-error" => r with { NativeError = 5 }, "kill-error" => r with { KillError = 5 },
            "not-reaped" => r with { Reaped = false }, "quarantine" => r with { QuarantineObserved = true },
            "primary-accounting" => r with { PrimaryAccountingRejection = rejection },
            "secondary-accounting" => r with { SecondaryAccountingRejection = rejection },
            "wrong-exit" => r with { ActualHelperExitCode = 17 }, "work-reset" => r with { WorkMilliseconds = 500 },
            "reap-overrun" => r with { ReapMilliseconds = 3001 },
            _ => r with { Milestones = r.Milestones & ~HelperMilestone.InspectSent }
        };
        Assert.False(ExpectedBlocked(a, r));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("missing-entry")]
    [InlineData("wrong-helper-root")]
    [InlineData("wrong-helper-case")]
    [InlineData("entry-before-write")]
    [InlineData("entry-after-stop")]
    [InlineData("cooperative")]
    [InlineData("unscheduled")]
    [InlineData("early-fire")]
    [InlineData("late-fire")]
    [InlineData("wrong-trigger")]
    [InlineData("stale-latch")]
    [InlineData("deadline-reset")]
    [InlineData("wrong-case")]
    [InlineData("reap-overrun")]
    [InlineData("ack-overrun")]
    [InlineData("terminal-overrun")]
    [InlineData("wrong-frequency")]
    [InlineData("missing-io-drain")]
    [InlineData("missing-timer-drain")]
    [InlineData("late-timer-drain")]
    [InlineData("aggregate-acks")]
    public void MissingOrContradictoryFaultTimingNeverQualifies(string change)
    {
        var a = Blocked(); var t = a.BlockedControl!;
        a = change switch
        {
            "missing" => a with { BlockedControl = null },
            "missing-entry" => a with { BlockedControl = t with { Helper = null } },
            "wrong-helper-root" => a with { BlockedControl = t with { Helper = t.Helper! with { Root = new(21, 200) } } },
            "wrong-helper-case" => a with { BlockedControl = t with { Helper = t.Helper! with { Binding = Binding() } } },
            "entry-before-write" => a with { BlockedControl = t with { Helper = t.Helper! with { InspectValidatedAt = 1340 } } },
            "entry-after-stop" => a with { BlockedControl = t with { Helper = t.Helper! with { BlockEnteredAt = 2000 } } },
            "cooperative" => a with { BlockedControl = t with { Helper = t.Helper! with { BlockMilliseconds = 0 } } },
            "unscheduled" => a with { BlockedControl = t with { CancellationScheduledAt = 0 } },
            "early-fire" => a with { BlockedControl = t with { CancellationFiredAt = 1800 } },
            "late-fire" => a with { BlockedControl = t with { CancellationFiredAt = 2000 } },
            "wrong-trigger" => a with { BlockedControl = t with { First = t.First! with { Trigger = StopTrigger.WorkDeadline } } },
            "stale-latch" => a with { BlockedControl = t with { TerminationLatch = 1899 } },
            "deadline-reset" => a with { BlockedControl = t with { WorkDueAt = 21360 } },
            "wrong-case" => a with { BlockedControl = t with { Binding = Binding() } },
            "reap-overrun" => a with { Release = a.Release! with { Timestamp = 4901 } },
            "ack-overrun" => a with { Coverage = [a.Coverage[0] with { Timestamp = 2002 }, .. a.Coverage.Skip(1)] },
            "terminal-overrun" => a with { ObserverTerminal = a.ObserverTerminal! with { Timestamp = 2500 } },
            "missing-io-drain" => a with { BlockedControl = t with { IoDrainedAt = 0 } },
            "missing-timer-drain" => a with { BlockedControl = t with { CancellationTimerDrainedAt = 0 } },
            "late-timer-drain" => a with { BlockedControl = t with { CancellationTimerDrainedAt = 3000 } },
            "aggregate-acks" => a with { Coverage = a.Coverage.Select((c, i) => c with { Timestamp = a.Snapshots[i].EndedAt + 600 }).ToArray() },
            _ => a with { BlockedControl = t with { Frequency = 1001 } }
        };
        Assert.NotEqual(AccountingReason.None, Qualify(a));
    }

    [Theory]
    [InlineData("missing-phase")]
    [InlineData("extra-phase")]
    [InlineData("wrong-phase")]
    [InlineData("missing-coverage")]
    [InlineData("wrong-final-sequence")]
    [InlineData("release-order")]
    [InlineData("extra-lifetime")]
    [InlineData("wrong-policy")]
    [InlineData("wrong-exit")]
    public void NegativePrefixStillRequiresCompleteLifetimeAndTerminalGrammar(string change)
    {
        var a = Blocked();
        a = change switch
        {
            "missing-phase" => a with { Snapshots = a.Snapshots.Take(3).ToArray() },
            "extra-phase" => a with { Snapshots = [.. a.Snapshots, Snapshot(a.Binding, 4, "post-inspect")] },
            "wrong-phase" => a with { Snapshots = [.. a.Snapshots.Take(3), a.Snapshots[3] with { Phase = "pre-stop" }] },
            "missing-coverage" => a with { Coverage = a.Coverage.Take(3).ToArray() },
            "wrong-final-sequence" => a with { FinalJob = a.FinalJob! with { Snapshot = a.FinalJob.Snapshot with { Sequence = 6 } } },
            "release-order" => a with { FinalJob = a.FinalJob! with { OwnerReferencesReleasedAt = 2500 } },
            "extra-lifetime" => a with { FinalJob = a.FinalJob! with { Snapshot = a.FinalJob.Snapshot with
            { After = a.FinalJob.Snapshot.After with { TotalProcesses = 2 } } } },
            "wrong-policy" => a with { Binding = a.Binding with { Request = a.Binding.Request with { CasePolicy = "Inspection.RootHelperOnly.v1" } } },
            _ => a with { OwnerExits = a.OwnerExits! with { Exits = [a.OwnerExits.Exits[0] with { ExitCode = 17 }] } }
        };
        Assert.NotEqual(AccountingReason.None, Qualify(a));
    }

    [Theory]
    [InlineData(StopTrigger.CancellationInjection)]
    [InlineData(StopTrigger.WorkDeadline)]
    [InlineData(StopTrigger.ExplicitStop)]
    public void FirstStopAndOriginalDueAreImmutableAcrossDuplicateRacingTriggers(StopTrigger first)
    {
        var state = new BlockedStopState(100, 1000);
        state.RecordInspectWrite(1350, 1360); state.ScheduleCancellation(1370); state.RecordCancellationFire(1890);
        Assert.True(state.TryStop(first, 1900));
        Parallel.For(0, 64, i => Assert.False(state.TryStop((StopTrigger)(i % 4), 2000 + i)));
        Assert.Equal(new FirstStop(first, 1900), state.First);
        Assert.Equal(20100, state.WorkDueAt);
        Assert.Equal(1860, state.CancellationDueAt);
    }

    [Theory]
    [InlineData(20099)]
    [InlineData(20601)]
    public void DeadlineRequiresFixedDueAndObservedRequestWindow(long stop)
    {
        var a = Blocked("Deadline");
        a = a with { BlockedControl = a.BlockedControl! with { First = new(StopTrigger.WorkDeadline, stop), TerminationLatch = stop } };
        Assert.NotEqual(AccountingReason.None, Qualify(a));
    }

    [Fact]
    public void AggregateAckBudgetRejectsSerialOtherwiseValidPhaseEnvelopes()
    {
        var a = Blocked();
        var snapshots = a.Snapshots.Select((row, i) => row with { StartedAt = 1000 + 700 * i, EndedAt = 1001 + 700 * i }).ToArray();
        var t = a.BlockedControl!;
        a = a with
        {
            Snapshots = snapshots,
            Coverage = snapshots.Select(Cover).Select((row, i) => row with { Timestamp = snapshots[i].EndedAt + 600 }).ToArray(),
            BlockedControl = t with { InspectWriteStartedAt = 4000, InspectWrittenAt = 4010, CancellationScheduledAt = 4020,
                CancellationDueAt = 4510, CancellationFiredAt = 4520, First = new(StopTrigger.CancellationInjection, 4530),
                TerminationLatch = 4530, Helper = t.Helper! with { InspectValidatedAt = 4025, BlockEnteredAt = 4030 },
                IoDrainedAt = 4535, CancellationTimerDrainedAt = 4536 },
            OwnerExits = a.OwnerExits! with { Timestamp = 4550, Exits = [Exit(4540)] },
            ObserverTerminal = a.ObserverTerminal! with { Timestamp = 4571, ReleasedAt = 4570, Exits = [Exit(4560)] },
            FinalJob = a.FinalJob! with { OwnerReferencesReleasedAt = 4555, ObserverReferencesReleasedAt = 4570,
                Snapshot = a.FinalJob.Snapshot with { StartedAt = 4590, EndedAt = 4591 } },
            Release = a.Release! with { Timestamp = 4610 }
        };
        Assert.NotEqual(AccountingReason.None, Qualify(a));
        a = a with { Coverage = a.Coverage.Select((row, i) => row with { Timestamp = snapshots[i].EndedAt + 450 }).ToArray() };
        Assert.Equal(AccountingReason.None, Qualify(a));
    }

    [Fact]
    public void DeadlineCannotBorrowCancellationTimerOrCompletedInspectEvidence()
    {
        var a = Blocked("Deadline"); var t = a.BlockedControl!;
        Assert.False(ExpectedBlocked(a, BlockedOwner(a) with { Milestones = (HelperMilestone)255 }));
        Assert.False(ExpectedBlocked(a, BlockedOwner(a) with { DeadlineExpired = false }));
        Assert.NotEqual(AccountingReason.None, Qualify(a with { BlockedControl = t with { CancellationScheduledAt = 1370 } }));
        Assert.NotEqual(AccountingReason.None, Qualify(a with { BlockedControl = t with { CancellationFiredAt = 1890 } }));
        Assert.NotEqual(AccountingReason.None, Qualify(a with { BlockedControl = t with { CancellationTimerDrainedAt = 20110 } }));
        Assert.False(ContainmentCaseOracle.Expected(ContainmentCase.Inspection,
            BlockedOwner(a) with { Outcome = "Inspected", DeadlineExpired = false, Milestones = (HelperMilestone)255 },
            true, false, 1, false, Image, Hash));
    }

    [Theory]
    [InlineData("prior-lifetime")]
    [InlineData("successful-query-error")]
    [InlineData("successful-coverage-error")]
    [InlineData("final-reason")]
    public void ContradictorySuccessFieldsOrNonemptyBaselineNeverQualifyBlockedCase(string change)
    {
        var a = Blocked(); var baseline = a.Snapshots[0];
        a = change switch
        {
            "prior-lifetime" => a with { Snapshots = [baseline with { Ledger = [RootRow()],
                Before = baseline.Before with { TotalProcesses = 1 }, After = baseline.After with { TotalProcesses = 1 } }, .. a.Snapshots.Skip(1)],
                Coverage = [a.Coverage[0] with { Retained = [Root] }, .. a.Coverage.Skip(1)] },
            "successful-query-error" => a with { Snapshots = [baseline with { Before = baseline.Before with { NativeError = 5 } }, .. a.Snapshots.Skip(1)] },
            "successful-coverage-error" => a with { Coverage = [a.Coverage[0], a.Coverage[1] with
                { Rows = [a.Coverage[1].Rows[0] with { NativeError = 5 }] }, .. a.Coverage.Skip(2)] },
            _ => a with { FinalJob = a.FinalJob! with { Reason = AccountingReason.QueryFailed } }
        };
        Assert.NotEqual(AccountingReason.None, Qualify(a));
    }

    [Fact]
    public void ActualSimultaneousStopRaceHasExactlyOneImmutableWinner()
    {
        var state = new BlockedStopState(100, 1000); int winners = 0;
        Parallel.For(0, 128, i => { if (state.TryStop((StopTrigger)(i % 4), 1900 + i)) Interlocked.Increment(ref winners); });
        Assert.Equal(1, winners); var first = state.First;
        Assert.NotNull(first); Assert.False(state.TryStop(StopTrigger.ExplicitStop, 9000));
        Assert.Same(first, state.First); Assert.Equal(20100, state.WorkDueAt);
    }

    [Fact]
    public void OnlyAssignedCasePoliciesAreAdmissibleAndInspectionStaysSixPhases()
    {
        var expected = new[] { ContainmentCase.Inspection, ContainmentCase.Cancellation, ContainmentCase.Deadline,
            ContainmentCase.ChildCrash, ContainmentCase.MalformedControl, ContainmentCase.WrongNonce, ContainmentCase.WrongRequest,
            ContainmentCase.WrongPid, ContainmentCase.PeerPidMismatch, ContainmentCase.PeerSessionMismatch, ContainmentCase.AttributeFailure, ContainmentCase.InheritanceFailure, ContainmentCase.CreateFailure, ContainmentCase.ContainmentFailure,
            ContainmentCase.Descendant, ContainmentCase.ParentDeathAfterCreation, ContainmentCase.ParentDeathBeforeResume, ContainmentCase.ParentDeathBeforeNativePermit };
        Assert.Equal(expected.Order(), Enum.GetValues<ContainmentCase>().Where(ContainmentCasePolicy.Allowed).Order());
        var policies = expected.Select(ContainmentCasePolicy.For).ToArray();
        Assert.True(ContainmentCasePolicy.ValidManifestPolicies(policies));
        Assert.False(ContainmentCasePolicy.ValidManifestPolicies(null));
        Assert.False(ContainmentCasePolicy.ValidManifestPolicies([.. policies, "Descendant.v1"]));
        Assert.False(ContainmentCasePolicy.ValidManifestPolicies([policies[0], policies[0], policies[2]]));
        Assert.Equal(6, ContainmentCasePolicy.Phases("Inspection").Length);
        Assert.Equal(AccountingReason.None, Qualify(Good()));
        var shortInspection = Good() with { Snapshots = Good().Snapshots.Take(4).ToArray() };
        Assert.NotEqual(AccountingReason.None, Qualify(shortInspection));
    }
}
