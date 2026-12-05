using System.Text.Json;
using RoomFlow.AirPlay.Containment;

namespace RoomFlow.Tests;

public sealed partial class RetainedTreeRegressionTests
{
    public static TheoryData<long, long, long, long, bool> RootLaunchChronologies => new()
    {
        { 1150, 1160, 1170, 1180, false }, // Review F1: entire API/retention sequence after inventory.
        { 1050, 1150, 1160, 1180, false }, // API return alone is already too late.
        { 1050, 1060, 1160, 1180, false }, // Identity retention alone is too late.
        { 1050, 1060, 1099, 1150, true },
        { 1050, 1100, 1100, 1150, true }, // Same monotonic tick as inventory start is legitimate.
        { 1050, 1060, 1101, 1150, false },
        { 1050, 1060, 1070, 1199, true } // Publication follows after-creation acknowledgement.
    };

    private static T OriginalJson<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value,
        new JsonSerializerOptions(AccountingFiles.Json) { MaxDepth = 12 }),
        new JsonSerializerOptions(AccountingFiles.Json) { MaxDepth = 12 })!;

    [Theory]
    [MemberData(nameof(RootLaunchChronologies))]
    public void RootApiReturnAndRetentionPrecedeFirstInventoryInStrictOrdinaryEvidence(
        long start, long returned, long retained, long published, bool accepted)
    {
        var tree = GoodTree();
        var launch = tree.Launch! with { StartedAt = start, ReturnedAt = returned, RetainedAt = retained, BeforeResumeAt = published };
        // Every counterexample is internally ordered; rejection must reconcile the original inventory.
        Assert.True(InertLaunchContract.Valid(launch, tree.Binding, Root, Image, Hash, tree.Snapshots[2].StartedAt));
        var owner = OwnerResult(tree with { Launch = launch });
        Assert.Equal(accepted, ProcessAccountingOracle.Qualify(owner.Accounting, Root, Image, Hash) == AccountingReason.None);
        Assert.Equal(accepted, Case(owner));
        Assert.Equal(accepted, Case(OriginalJson(owner)));
    }

    [Theory]
    [MemberData(nameof(RootLaunchChronologies))]
    public void EveryStrictInstrumentedDeathPrefixReconcilesOriginalRootLaunch(
        long start, long returned, long retained, long published, bool accepted)
    {
        foreach (var value in new[] { ContainmentCase.ParentDeathAfterCreation, ContainmentCase.ParentDeathBeforeResume,
            ContainmentCase.ParentDeathBeforeNativePermit })
        {
            var death = GoodDeath(value);
            death = death with { Launch = death.Launch with { StartedAt = start, ReturnedAt = returned,
                RetainedAt = retained, BeforeResumeAt = published } };
            Assert.Equal(accepted, InstrumentedDeathOracle.Expected(death, Image, Hash));
            Assert.Equal(accepted, InstrumentedDeathOracle.Expected(OriginalJson(death), Image, Hash));
        }
    }

    [Fact]
    public void RetainedRootRowsCannotPredateIdentityRetentionAnywhereInOrdinaryOrDeathHistory()
    {
        static JobSnapshot EarlyRootRow(JobSnapshot s)
        {
            var rows = s.Members.Select(row => row.Role == ProcessRole.RootHelper ? row with { Timestamp = 1069 } : row).ToArray();
            return s with { Members = rows, Ledger = rows };
        }
        var tree = GoodTree();
        for (int index = 1; index < tree.Snapshots.Length; index++)
        {
            var snapshots = tree.Snapshots.ToArray(); snapshots[index] = EarlyRootRow(snapshots[index]);
            var changed = tree with { Snapshots = snapshots, Coverage = snapshots.Select(Cover).ToArray() };
            Assert.False(Case(OriginalJson(OwnerResult(changed))));
        }
        foreach (var value in new[] { ContainmentCase.ParentDeathAfterCreation, ContainmentCase.ParentDeathBeforeResume,
            ContainmentCase.ParentDeathBeforeNativePermit })
        {
            var death = GoodDeath(value);
            for (int index = 1; index < death.Snapshots.Length; index++)
            {
                var snapshots = death.Snapshots.ToArray(); snapshots[index] = EarlyRootRow(snapshots[index]);
                Assert.False(InstrumentedDeathOracle.Expected(OriginalJson(death with
                    { Snapshots = snapshots, Coverage = snapshots.Select(Cover).ToArray() }), Image, Hash));
            }
        }
    }
}

public sealed partial class ProcessAccountingRegressionTests
{
    [Theory]
    [InlineData(1150, 1160, 1170, false)]
    [InlineData(1050, 1150, 1160, false)]
    [InlineData(1050, 1060, 1160, false)]
    [InlineData(1050, 1060, 1100, true)]
    public void RootOnlyOrdinaryCaseSharesLaunchToFirstInventoryChronology(long start, long returned, long retained, bool accepted)
    {
        var good = Good();
        good = good with { Launch = good.Launch! with { StartedAt = start, ReturnedAt = returned,
            RetainedAt = retained, BeforeResumeAt = 1190 } };
        Assert.Equal(accepted, Qualify(good) == AccountingReason.None);
        var options = new JsonSerializerOptions(AccountingFiles.Json) { MaxDepth = 12 };
        Assert.Equal(accepted, Qualify(JsonSerializer.Deserialize<ProcessAccountingResult>(JsonSerializer.Serialize(good, options), options)) == AccountingReason.None);
    }
}
