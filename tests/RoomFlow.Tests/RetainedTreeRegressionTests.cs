using System.Text.Json;
using System.Text.Json.Nodes;
using RoomFlow.AirPlay.Containment;

namespace RoomFlow.Tests;

// Synthetic evidence only. Never constructs a native collector, process, Job, pipe or mapping.
public sealed partial class RetainedTreeRegressionTests
{
    private static readonly InertProcessIdentity Owner = new(10, 100), Root = new(20, 200), Leaf = new(30, 300);
    private const string Image = @"C:\synthetic\RoomFlow.Containment.exe";
    private static readonly string Hash = new('A', 64);
    private static AccountingBinding Binding(ContainmentCase value) => new(2,
        new(Guid.NewGuid(), new('1', 40), new('2', 64), "synthetic", value.ToString(), ContainmentCasePolicy.For(value)), Owner, Guid.NewGuid());
    private static ProcessEvidence Row(bool leaf) => new(leaf ? 30 : 20, leaf ? Leaf : Root, true, Image,
        ImageEvidenceStatus.PinnedLockedPayload, Hash, 1234, leaf ? 20 : 10, leaf ? Root : Owner,
        leaf ? RelationshipStatus.BoundToRetainedMember : RelationshipStatus.BoundToRetainedOwner,
        leaf ? ProcessRole.InertDescendant : ProcessRole.RootHelper, true, 1000, AccountingReason.None, 0);
    private static InertDescendantReceipt Receipt(AccountingBinding binding) => new(binding, Root, Leaf, Image, Hash,
        0x0008040c, 1, true, true, true, 0, 1350, 1360, 1370, 1380, 1390, (HelperMilestone)127, true, 1395,
        1330, 1000, 1000);
    private static JobSnapshot Snapshot(AccountingBinding binding, int index, string phase, bool final = false)
    {
        bool tree = ContainmentCasePolicy.HasDescendant(Enum.Parse<ContainmentCase>(binding.Request.Case));
        uint total = index == 0 ? 0u : tree && index >= 4 ? 2u : 1u;
        uint active = final ? 0 : total;
        ProcessEvidence[] ledger = total == 0 ? [] : total == 1 ? [Row(false)] : [Row(false), Row(true)];
        ledger = ledger.Select(row => row with { Timestamp = final ? 1500 : 1000 + index * 100 }).ToArray();
        var query = new JobAccountingQuery(true, total, active, 0, 0);
        return new(binding, index, phase, final ? InventoryKind.FinalEmptyJob : InventoryKind.CompleteJobSnapshot,
            final ? 2300 : 1000 + index * 100, final ? 2301 : 1001 + index * 100, 1000, query,
            new(true, active, active, 4, 8 + active * 8, final ? [] : ledger.Select(row => row.ObservedPid).ToArray(), 0), query,
            final ? [] : ledger, ledger, AccountingStatus.Complete, AccountingReason.None);
    }
    private static CoverageReceipt Cover(JobSnapshot s) => new(s.Binding, s.Sequence,
        s.Members.Select(row => new ObserverCoverage(row, row.Identity, row.ImagePath, row.ImageStatus, row.Sha256,
            ProcessWaitState.Alive, s.EndedAt + 1, AccountingReason.None, 0, row.ParentPid)).ToArray(),
        s.Ledger.Select(row => row.Identity!).ToArray(), 0, s.EndedAt + 2);
    private static ProcessExitEvidence Exit(InertProcessIdentity id, long tick) => new(id, Image, ProcessWaitState.Exited,
        tick, true, 0x504f33, id.CreationTime + 100, AccountingReason.None, 0);
    private static InertLaunchReceipt Launch(AccountingBinding b) => new(b, Root, Image, Hash, 3,
        InertLaunchContract.Arguments(Owner), true, 0, 1050, 1060, 1070, 1150);
    private static ProcessAccountingResult GoodTree()
    {
        var b = Binding(ContainmentCase.Descendant);
        var snapshots = ContainmentCasePolicy.Phases("Descendant").Select((phase, i) => Snapshot(b, i, phase)).ToArray();
        return new(b, snapshots, snapshots.Select(Cover).ToArray(),
            new(b, snapshots[^1].Ledger, [Exit(Root, 1900), Exit(Leaf, 1901)], true, 2000),
            new(b, [Exit(Root, 2100), Exit(Leaf, 2101)], 0, true, 2200, 2201),
            new(b, Snapshot(b, 6, "final-empty", true), true, true, 2050, 2200, AccountingReason.None),
            new(b, true, true, true, true, 2400), Launch(b), AccountingStatus.Complete, AccountingReason.None,
            Descendant: Receipt(b));
    }
    private static InstrumentedDeathEvidence GoodDeath(ContainmentCase value)
    {
        var b = Binding(value); var snapshots = ContainmentCasePolicy.Phases(value.ToString()).Select((p, i) => Snapshot(b, i, p)).ToArray();
        var children = snapshots[^1].Ledger.Select(row => row.Identity!).ToArray();
        var point = new InstrumentedDeathPoint(b, new(ContainmentCasePolicy.DeathPhase(value), Owner, children,
            1600, 900, 0, false, false, 800, true, true, true, InventoryKind.CompleteJobSnapshot), snapshots.Length - 1);
        return new(b, point, snapshots, snapshots.Select(Cover).ToArray(), Launch(b), ContainmentCasePolicy.HasDescendant(value) ? Receipt(b) : null,
            children.Select(id => new InertProcessObservation(id, ProcessWaitState.Alive, 1690)).ToArray(),
            children.Select(id => new InertProcessObservation(id, ProcessWaitState.Exited, 1800)).ToArray(),
            children.Select(id => Exit(id, 1810)).ToArray(), 1700, 1701, 1000, 0, 0, true, true, true, false, true, 1900);
    }

    [Fact]
    public void TwoExactRolesRequireBothRetainedExitSetsAndEmptyJobResourceOrder()
    {
        var good = GoodTree();
        Assert.Equal(AccountingReason.None, ProcessAccountingOracle.Qualify(good, Root, Image, Hash));
        var owner = new ContainmentOwnerResult("Inspected", true, false, false, false, 0, 1000, 200, "Control",
            Milestones: (HelperMilestone)255, ActualHelperExitCode: 0x504f33, HelperProcessId: 20, HelperCreationTime: 200, Accounting: good);
        Assert.True(ContainmentCaseOracle.Expected(ContainmentCase.Descendant, owner, true, false, 0, false, Image, Hash));
        Assert.False(ContainmentCaseOracle.Expected(ContainmentCase.Descendant, owner with { Accounting = null }, true, false, 2, false, Image, Hash));
        Assert.False(ContainmentCaseOracle.Expected(ContainmentCase.Descendant, owner, true, true, 2, false, Image, Hash));
    }

    [Theory]
    [InlineData("missing-receipt")]
    [InlineData("foreign-receipt")]
    [InlineData("wrong-parent")]
    [InlineData("wrong-leaf")]
    [InlineData("wrong-mask")]
    [InlineData("job-handle-inherited")]
    [InlineData("no-authentication")]
    [InlineData("root-reference-held")]
    [InlineData("future-authentication")]
    [InlineData("failed-create")]
    [InlineData("unknown-role")]
    [InlineData("unbound-relation")]
    [InlineData("owner-exit-omitted")]
    [InlineData("observer-exit-omitted")]
    [InlineData("duplicate-exit")]
    [InlineData("observer-reference-held")]
    [InlineData("job-not-empty")]
    [InlineData("unobserved-lifetime")]
    [InlineData("job-not-closed")]
    public void CountOrMatchingImageNeverSubstitutesForTwoRoleEvidence(string fault)
    {
        var r = GoodTree(); var d = r.Descendant!;
        r = fault switch
        {
            "missing-receipt" => r with { Descendant = null },
            "foreign-receipt" => r with { Descendant = d with { Binding = Binding(ContainmentCase.Descendant) } },
            "wrong-parent" => r with { Descendant = d with { Root = Owner } },
            "wrong-leaf" => r with { Descendant = d with { Leaf = new(30, 301) } },
            "wrong-mask" => r with { Descendant = d with { CreationFlags = 0x0108040c } },
            "job-handle-inherited" => r with { Descendant = d with { InheritedHandleCount = 2, InheritedRootOnly = false } },
            "no-authentication" => r with { Descendant = d with { Milestones = HelperMilestone.HelloAccepted } },
            "root-reference-held" => r with { Descendant = d with { RootProcessReferencesReleased = false } },
            "future-authentication" => r with { Descendant = d with { AuthenticatedAt = 3000 } },
            "failed-create" => r with { Descendant = d with { ApiSucceeded = false } },
            "unknown-role" => ChangeLeaf(r, row => row with { Role = ProcessRole.Unknown }),
            "unbound-relation" => ChangeLeaf(r, row => row with { ParentIdentity = Owner, Relationship = RelationshipStatus.BoundToRetainedOwner }),
            "owner-exit-omitted" => r with { OwnerExits = r.OwnerExits! with { Exits = [Exit(Root, 1900)] } },
            "observer-exit-omitted" => r with { ObserverTerminal = r.ObserverTerminal! with { Exits = [Exit(Root, 2100)] } },
            "duplicate-exit" => r with { ObserverTerminal = r.ObserverTerminal! with { Exits = [Exit(Root, 2100), Exit(Root, 2101)] } },
            "observer-reference-held" => r with { ObserverTerminal = r.ObserverTerminal! with { AllProcessReferencesReleased = false } },
            "job-not-empty" => r with { FinalJob = r.FinalJob! with { Snapshot = r.FinalJob.Snapshot with { Members = [Row(true)] } } },
            "unobserved-lifetime" => r with { FinalJob = r.FinalJob! with { Snapshot = r.FinalJob.Snapshot with { After = r.FinalJob.Snapshot.After with { TotalProcesses = 3 } } } },
            _ => r with { Release = r.Release! with { JobClosed = false } }
        };
        Assert.NotEqual(AccountingReason.None, ProcessAccountingOracle.Qualify(r, Root, Image, Hash));
    }

    private static ProcessAccountingResult ChangeLeaf(ProcessAccountingResult r, Func<ProcessEvidence, ProcessEvidence> change)
    {
        var s = r.Snapshots.ToArray(); var row = change(s[4].Members.Single(member => member.Identity == Leaf));
        var root = s[4].Members.Single(member => member.Identity == Root);
        s[4] = s[4] with { Members = [root, row], Ledger = [root, row] };
        var c = r.Coverage.ToArray(); c[4] = Cover(s[4]);
        return r with { Snapshots = s, Coverage = c };
    }

    [Theory]
    [InlineData(ContainmentCase.ParentDeathAfterCreation)]
    [InlineData(ContainmentCase.ParentDeathBeforeResume)]
    [InlineData(ContainmentCase.ParentDeathBeforeNativePermit)]
    public void OnlyExactInstrumentedScopeUsesIndependentCompleteRetainedInventory(ContainmentCase value)
    {
        var e = GoodDeath(value);
        Assert.True(InstrumentedDeathOracle.Expected(e, Image, Hash));
        Assert.False(ContainmentCasePolicy.Allowed(ContainmentCase.ParentDeathDuringCreation));
        Assert.Equal(value == ContainmentCase.ParentDeathBeforeNativePermit ? 2 : 1, e.Exits.Length);
    }

    [Theory]
    [InlineData("foreign-point")]
    [InlineData("missing-snapshot")]
    [InlineData("missing-coverage")]
    [InlineData("coverage-omission")]
    [InlineData("extra-retained")]
    [InlineData("wrong-identity")]
    [InlineData("missing-launch")]
    [InlineData("wrong-phase")]
    [InlineData("kernel-phase")]
    [InlineData("root-only-inventory")]
    [InlineData("stale-phase")]
    [InlineData("dead-before")]
    [InlineData("missing-before")]
    [InlineData("future-sample")]
    [InlineData("stale-sample")]
    [InlineData("slow-kill-return")]
    [InlineData("deadline-margin")]
    [InlineData("failsafe-margin")]
    [InlineData("prior-stop")]
    [InlineData("latch-before")]
    [InlineData("latch-after")]
    [InlineData("forced-cleanup")]
    [InlineData("no-injection")]
    [InlineData("owner-still-alive")]
    [InlineData("unreleased")]
    [InlineData("late-release")]
    [InlineData("late-exit")]
    [InlineData("missing-exit")]
    [InlineData("failed-exit-query")]
    public void DeathCannotQualifyStaleMissingOrRepairedEvidence(string fault)
    {
        var e = GoodDeath(ContainmentCase.ParentDeathBeforeNativePermit); var p = e.Point; var phase = p.Checkpoint;
        e = fault switch
        {
            "foreign-point" => e with { Point = p with { Binding = Binding(ContainmentCase.ParentDeathBeforeNativePermit) } },
            "missing-snapshot" => e with { Snapshots = e.Snapshots[..^1] },
            "missing-coverage" => e with { Coverage = e.Coverage[..^1] },
            "coverage-omission" => e with { Coverage = [.. e.Coverage[..^1], e.Coverage[^1] with { OmissionCount = 1 }] },
            "extra-retained" => e with { Coverage = [.. e.Coverage[..^1], e.Coverage[^1] with { Retained = [Root, Leaf, new(40, 400)] }] },
            "wrong-identity" => e with { Point = p with { Checkpoint = phase with { Children = [Root, new(30, 301)] } } },
            "missing-launch" => e with { Launch = e.Launch with { ApiSucceeded = false } },
            "wrong-phase" => e with { Point = p with { Checkpoint = phase with { Phase = "before-resume" } } },
            "kernel-phase" => e with { Binding = e.Binding with { Request = e.Binding.Request with { Case = "ParentDeathDuringCreation" } } },
            "root-only-inventory" => e with { Point = p with { Checkpoint = phase with { InventoryKind = InventoryKind.KnownRootOnly } } },
            "stale-phase" => e with { Point = p with { Checkpoint = phase with { Timestamp = 1100 } } },
            "dead-before" => e with { Before = [e.Before[0], e.Before[1] with { State = ProcessWaitState.Exited }] },
            "missing-before" => e with { Before = [e.Before[0]] },
            "future-sample" => e with { Before = [e.Before[0], e.Before[1] with { Timestamp = 1701 }] },
            "stale-sample" => e with { Before = [e.Before[0], e.Before[1] with { Timestamp = 1674 }] },
            "slow-kill-return" => e with { KillReturnedAt = 1716 },
            "deadline-margin" => e with { Point = p with { Checkpoint = phase with { DeadlineArmedAt = 1 } }, KillRequestedAt = 20000 },
            "failsafe-margin" => e with { Point = p with { Checkpoint = phase with { OwnerStartedAt = 1 } }, KillRequestedAt = 30000 },
            "prior-stop" => e with { Point = p with { Checkpoint = phase with { FirstTerminationAt = 1650 } } },
            "latch-before" => e with { LatchBefore = 1650 }, "latch-after" => e with { LatchAfter = 1701 },
            "forced-cleanup" => e with { ForcedCleanup = true }, "no-injection" => e with { KillInjected = false },
            "owner-still-alive" => e with { OwnerExited = false }, "unreleased" => e with { ObserverReferencesReleased = false },
            "late-release" => e with { ReferencesReleasedAt = 4701 },
            "late-exit" => e with { Exits = [e.Exits[0], e.Exits[1] with { Timestamp = 4701 }] },
            "missing-exit" => e with { Exits = [e.Exits[0]] },
            _ => e with { Exits = [e.Exits[0], e.Exits[1] with { ExitQuerySucceeded = false }] }
        };
        Assert.False(InstrumentedDeathOracle.Expected(e, Image, Hash));
    }

    [Fact]
    public void NewReceiptsRequireEveryConstructorFieldAndRejectForeignFields()
    {
        var e = GoodDeath(ContainmentCase.ParentDeathBeforeNativePermit);
        AssertStrict(e.Point); AssertStrict(e.Descendant!); AssertStrict(e);
    }
    private static void AssertStrict<T>(T record)
    {
        var original = JsonSerializer.SerializeToNode(record, AccountingFiles.Json)!.AsObject();
        foreach (string key in original.Select(property => property.Key).ToArray())
        {
            var changed = JsonNode.Parse(original.ToJsonString())!.AsObject(); changed.Remove(key);
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<T>(changed.ToJsonString(), AccountingFiles.Json));
        }
        original["Unknown"] = true;
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<T>(original.ToJsonString(), AccountingFiles.Json));
    }
}
