using System.Text.Json;
using System.Text.Json.Nodes;
using RoomFlow.AirPlay.Containment;

namespace RoomFlow.Tests;

public sealed partial class RetainedTreeRegressionTests
{
    private static ContainmentOwnerResult OwnerResult(ProcessAccountingResult tree) => new("Inspected", true, false, false, false,
        0, 1000, 200, "Control", Milestones: (HelperMilestone)255, ActualHelperExitCode: 0x504f33,
        HelperProcessId: Root.ProcessId, HelperCreationTime: Root.CreationTime, Accounting: tree);
    private static bool Case(ContainmentOwnerResult owner) =>
        ContainmentCaseOracle.Expected(ContainmentCase.Descendant, owner, true, false, 0, false, Image, Hash);

    [Theory]
    [InlineData(950)] // Even the baseline claims a complete empty Job after bootstrap starts.
    [InlineData(1050)]
    [InlineData(1150)] // Reviewer's already-authenticated leaf before before-resume/pre-inspect.
    [InlineData(1250)] // Original inconsistent positive authenticated before pre-inspect.
    [InlineData(1302)] // Pre-inspect independent coverage has not completed.
    public void LeafCannotDisappearFromAnyCompleteRootOnlyPrefix(long started)
    {
        var tree = GoodTree();
        var early = tree.Descendant! with { BootstrapStartedAt = started, StartedAt = started,
            ReturnedAt = started + 10, RetainedAt = started + 20, ResumedAt = started + 30,
            AuthenticatedAt = started + 40, ReferencesReleasedAt = started + 45 };
        Assert.True(RetainedTreeContract.Valid(early, tree.Binding, Root, Image, Hash, 1400));
        Assert.NotEqual(AccountingReason.None, ProcessAccountingOracle.Qualify(tree with { Descendant = early }, Root, Image, Hash));
        Assert.False(Case(OwnerResult(tree with { Descendant = early })));
        var death = GoodDeath(ContainmentCase.ParentDeathBeforeNativePermit);
        Assert.False(InstrumentedDeathOracle.Expected(death with { Descendant = early with { Binding = death.Binding } }, Image, Hash));
    }

    [Fact]
    public void OriginalReviewerEarlyAuthenticationIsRejectedWithoutChangingOtherRecords()
    {
        var tree = GoodTree();
        var early = tree.Descendant! with { BootstrapStartedAt = 1140, StartedAt = 1150, ReturnedAt = 1160,
            RetainedAt = 1170, ResumedAt = 1180, AuthenticatedAt = 1190, ReferencesReleasedAt = 1195 };
        Assert.False(Case(OwnerResult(tree with { Descendant = early })));
        var death = GoodDeath(ContainmentCase.ParentDeathBeforeNativePermit);
        Assert.False(InstrumentedDeathOracle.Expected(death with { Descendant = early with { Binding = death.Binding } }, Image, Hash));
    }

    [Theory]
    [InlineData(false, false, 1200)]
    [InlineData(false, true, 1200)]
    [InlineData(true, false, 1200)]
    [InlineData(true, true, 1200)]
    [InlineData(false, false, 1502)] // After pre-stop snapshot, before its final live sample/receipt.
    [InlineData(false, true, 1502)]
    [InlineData(true, false, 1502)]
    [InlineData(true, true, 1502)]
    [InlineData(true, false, 1999)] // Observer queries only after the original owner exit receipt.
    [InlineData(true, true, 1999)]
    public void EveryRetainedExitQueryFollowsItsLastOriginalLiveEvidence(bool observer, bool leaf, long tick)
    {
        var tree = GoodTree(); int index = leaf ? 1 : 0;
        if (observer)
        {
            var rows = tree.ObserverTerminal!.Exits.ToArray(); rows[index] = rows[index] with { Timestamp = tick };
            tree = tree with { ObserverTerminal = tree.ObserverTerminal with { Exits = rows } };
        }
        else
        {
            var rows = tree.OwnerExits!.Exits.ToArray(); rows[index] = rows[index] with { Timestamp = tick };
            tree = tree with { OwnerExits = tree.OwnerExits with { Exits = rows } };
        }
        Assert.NotEqual(AccountingReason.None, ProcessAccountingOracle.Qualify(tree, Root, Image, Hash));
        Assert.False(Case(OwnerResult(tree)));
    }

    [Theory]
    [InlineData("WorkMilliseconds")]
    [InlineData("ReapMilliseconds")]
    public void OriginalOwnerJsonRequiresMeasuredTimesAndRejectsInvalidTypes(string key)
    {
        var options = new JsonSerializerOptions(AccountingFiles.Json) { MaxDepth = 12 };
        var original = JsonSerializer.SerializeToNode(OwnerResult(GoodTree()), options)!.AsObject();
        foreach (string mode in new[] { "missing", "null", "text", "fraction", "array" })
        {
            var node = original.DeepClone().AsObject();
            if (mode == "missing") node.Remove(key);
            else node[key] = mode switch { "null" => null, "text" => JsonValue.Create("0"),
                "fraction" => JsonValue.Create(0.5), _ => new JsonArray(0) };
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ContainmentOwnerResult>(node.ToJsonString(), options));
        }
        // Unrelated optional diagnostic defaults remain optional, without inventing measured time.
        original.Remove("NativeError");
        Assert.True(Case(JsonSerializer.Deserialize<ContainmentOwnerResult>(original.ToJsonString(), options)!));
    }

    [Theory]
    [InlineData(17)]
    [InlineData(0)]
    [InlineData(null)]
    public void SummaryExitMustAgreeWithBothRetainedRoleExits(int? exit) =>
        Assert.False(Case(OwnerResult(GoodTree()) with { ActualHelperExitCode = exit }));

    private static ProcessAccountingResult BootstrapDuration(long duration)
    {
        var tree = GoodTree(); var d = tree.Descendant!;
        long completed = d.BootstrapStartedAt + duration, delta = completed - d.ReferencesReleasedAt;
        var snapshots = tree.Snapshots.Select((s, i) => i < 4 ? s : s with { StartedAt = s.StartedAt + delta, EndedAt = s.EndedAt + delta }).ToArray();
        var final = tree.FinalJob!;
        return tree with
        {
            Descendant = d with { AuthenticatedAt = completed - 5, ReferencesReleasedAt = completed },
            Snapshots = snapshots, Coverage = snapshots.Select(Cover).ToArray(),
            OwnerExits = tree.OwnerExits! with { Exits = tree.OwnerExits.Exits.Select(row => row with { Timestamp = row.Timestamp + delta }).ToArray(), Timestamp = tree.OwnerExits.Timestamp + delta },
            ObserverTerminal = tree.ObserverTerminal! with { Exits = tree.ObserverTerminal.Exits.Select(row => row with { Timestamp = row.Timestamp + delta }).ToArray(), ReleasedAt = tree.ObserverTerminal.ReleasedAt + delta, Timestamp = tree.ObserverTerminal.Timestamp + delta },
            FinalJob = final with { Snapshot = final.Snapshot with { StartedAt = final.Snapshot.StartedAt + delta, EndedAt = final.Snapshot.EndedAt + delta }, OwnerReferencesReleasedAt = final.OwnerReferencesReleasedAt + delta, ObserverReferencesReleasedAt = final.ObserverReferencesReleasedAt + delta },
            Release = tree.Release! with { Timestamp = tree.Release.Timestamp + delta }
        };
    }

    [Theory]
    [InlineData(999, true)]
    [InlineData(1000, true)]
    [InlineData(1001, false)]
    [InlineData(1650, false)]
    public void BootstrapBudgetIncludesAuthenticationAndReferenceReleaseInOrdinaryAndDeathEvidence(long duration, bool accepted)
    {
        var tree = BootstrapDuration(duration); var d = tree.Descendant!;
        Assert.Equal(accepted, RetainedTreeContract.Valid(d, tree.Binding, Root, Image, Hash, d.ReferencesReleasedAt));
        Assert.Equal(accepted, Case(OwnerResult(tree)));
        var death = GoodDeath(ContainmentCase.ParentDeathBeforeNativePermit);
        long delta = d.ReferencesReleasedAt - 1395;
        death = death with { Descendant = d with { Binding = death.Binding },
            Snapshots = tree.Snapshots.Select(s => s with { Binding = death.Binding }).ToArray(),
            Point = death.Point with { Checkpoint = death.Point.Checkpoint with { Timestamp = 1600 + delta } },
            Before = death.Before.Select(row => row with { Timestamp = row.Timestamp + delta }).ToArray(),
            After = death.After.Select(row => row with { Timestamp = row.Timestamp + delta }).ToArray(),
            Exits = death.Exits.Select(row => row with { Timestamp = row.Timestamp + delta }).ToArray(),
            KillRequestedAt = death.KillRequestedAt + delta, KillReturnedAt = death.KillReturnedAt + delta,
            ReferencesReleasedAt = death.ReferencesReleasedAt + delta };
        death = death with { Coverage = death.Snapshots.Select(Cover).ToArray() };
        Assert.Equal(accepted, InstrumentedDeathOracle.Expected(death, Image, Hash));
    }

    [Theory]
    [InlineData("missing-start")]
    [InlineData("wrong-frequency")]
    [InlineData("expanded-budget")]
    [InlineData("late-release")]
    public void BootstrapCannotQualifyWithoutOriginalClockBudgetAndTimelyCleanup(string fault)
    {
        var tree = GoodTree(); var d = tree.Descendant!;
        d = fault switch { "missing-start" => d with { BootstrapStartedAt = 0 },
            "wrong-frequency" => d with { Frequency = 2000 }, "expanded-budget" => d with { BudgetMilliseconds = 2000 },
            _ => d with { ReferencesReleasedAt = 2400 } };
        Assert.False(Case(OwnerResult(tree with { Descendant = d })));
    }
}
