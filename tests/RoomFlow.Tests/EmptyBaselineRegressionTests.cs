using RoomFlow.AirPlay.Containment;
using RoomFlow.AirPlay.Helper;

namespace RoomFlow.Tests;

public sealed partial class ProcessAccountingRegressionTests
{
    [Theory]
    [InlineData("Inspection")]
    [InlineData("Cancellation")]
    [InlineData("Deadline")]
    public void EveryAdmittedCaseRequiresAFreshEmptyInitialJobAndCoverage(string name)
    {
        var good = name == "Inspection" ? Good() : Blocked(name);
        Assert.Equal(AccountingReason.None, Qualify(good));
        foreach (string change in new[] { "prior-lifetime", "ledger-only", "total-only", "before-total", "active",
            "before-active", "listed", "member", "retained", "stale-retained", "coverage-row", "omission", "foreign-coverage" })
        {
            var s = good.Snapshots[0]; var c = good.Coverage[0];
            switch (change)
            {
                case "prior-lifetime": s = s with { Before = s.Before with { TotalProcesses = 1 }, After = s.After with { TotalProcesses = 1 }, Ledger = [RootRow()] }; c = c with { Retained = [Root] }; break;
                case "ledger-only": s = s with { Ledger = [RootRow()] }; break;
                case "total-only": s = s with { Before = s.Before with { TotalProcesses = 1 }, After = s.After with { TotalProcesses = 1 } }; break;
                case "before-total": s = s with { Before = s.Before with { TotalProcesses = 1 } }; break;
                case "active": s = s with { Before = s.Before with { ActiveProcesses = 1 }, After = s.After with { ActiveProcesses = 1 } }; break;
                case "before-active": s = s with { Before = s.Before with { ActiveProcesses = 1 } }; break;
                case "listed": s = s with { Pids = new(true, 1, 1, 4, 16, [20], 0) }; break;
                case "member": s = s with { Members = [RootRow()] }; break;
                case "retained": c = c with { Retained = [Root] }; break;
                case "stale-retained": c = c with { Retained = [new(20, 199)] }; break;
                case "coverage-row": c = c with { Rows = good.Coverage[1].Rows }; break;
                case "omission": c = c with { OmissionCount = 1 }; break;
                default: c = c with { Binding = Binding() }; break;
            }
            var bad = good with { Snapshots = [s, .. good.Snapshots.Skip(1)], Coverage = [c, .. good.Coverage.Skip(1)] };
            Assert.NotEqual(AccountingReason.None, Qualify(bad));
            var owner = name == "Inspection" ? new ContainmentOwnerResult("Inspected", true, false, false, false, 0, 233, 29,
                "Control", Milestones: (HelperMilestone)255, ActualHelperExitCode: 0x504f33, HelperProcessId: 20,
                HelperCreationTime: 200, Accounting: bad) : BlockedOwner(bad);
            Assert.False(ContainmentCaseOracle.Expected(Enum.Parse<ContainmentCase>(name), owner, true, false, 1, false, Image, Hash));
        }
    }
}
