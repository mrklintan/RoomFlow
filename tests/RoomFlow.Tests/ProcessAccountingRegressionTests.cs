using System.Text.Json;
using System.Text.Json.Nodes;
using RoomFlow.AirPlay.Containment;
using RoomFlow.AirPlay.Helper;

namespace RoomFlow.Tests;

// Pure, synthetic R05 counterexample shapes. No native collector, process, mapping or CLI.
public sealed partial class ProcessAccountingRegressionTests
{
    private static readonly InertProcessIdentity Owner = new(10, 100), Root = new(20, 200);
    private const string Image = @"C:\synthetic\RoomFlow.Containment.exe";
    private static readonly string Hash = new('A', 64);
    private static AccountingBinding Binding() => new(2, new(Guid.NewGuid(), new('1', 40), new('2', 64), "synthetic-build", "Inspection"), Owner, Guid.NewGuid());
    private static ProcessEvidence RootRow() => new(20, Root, true, Image, ImageEvidenceStatus.PinnedLockedPayload, Hash, 1234,
        10, Owner, RelationshipStatus.BoundToRetainedOwner, ProcessRole.RootHelper, true, 900, AccountingReason.None, 0);
    private static JobSnapshot Snapshot(AccountingBinding binding, int seq, string phase, bool baseline = false, bool final = false)
    {
        uint count = baseline || final ? 0u : 1u, total = baseline ? 0u : 1u;
        var accounting = new JobAccountingQuery(true, total, count, 0, 0);
        var root = RootRow() with { Timestamp = final ? 1500 : 1000 + seq * 100 };
        return new(binding, seq, phase, final ? InventoryKind.FinalEmptyJob : InventoryKind.CompleteJobSnapshot,
            final ? 2300 : 1000 + seq * 100, final ? 2301 : 1001 + seq * 100, 1000, accounting,
            new(true, count, count, 4, 8 + count * 8, count == 0 ? [] : [20], 0), accounting,
            count == 0 ? [] : [root], baseline ? [] : [root], AccountingStatus.Complete, AccountingReason.None);
    }
    private static CoverageReceipt Cover(JobSnapshot snapshot) => new(snapshot.Binding, snapshot.Sequence,
        snapshot.Members.Select(row => new ObserverCoverage(row, row.Identity, row.ImagePath, row.ImageStatus, row.Sha256,
            ProcessWaitState.Alive, snapshot.EndedAt + 1, AccountingReason.None, 0, row.ParentPid)).ToArray(),
        snapshot.Ledger.Select(row => row.Identity!).ToArray(), 0, snapshot.EndedAt + 2);
    private static ProcessExitEvidence Exit(long tick) => new(Root, Image, ProcessWaitState.Exited, tick, true, 0x504f33, 300,
        AccountingReason.None, 0);
    private static ProcessAccountingResult Good()
    {
        var binding = Binding(); string[] phases = ["baseline", "after-creation", "before-resume", "pre-inspect", "post-inspect", "pre-stop"];
        var snapshots = phases.Select((phase, i) => Snapshot(binding, i, phase, i == 0)).ToArray();
        return new(binding, snapshots, snapshots.Select(Cover).ToArray(), new(binding, snapshots[^1].Ledger, [Exit(1900)], true, 2000),
            new(binding, [Exit(2100)], 0, true, 2200, 2201),
            new(binding, Snapshot(binding, 6, "final-empty", final: true), true, true, 2050, 2200, AccountingReason.None),
            new(binding, true, true, true, true, 2400),
            new(binding, Root, Image, Hash, 3, InertLaunchContract.Arguments(Owner), true, 0, 1050, 1060, 1070, 1190),
            AccountingStatus.Complete, AccountingReason.None);
    }
    private static AccountingReason Qualify(ProcessAccountingResult? result) => ProcessAccountingOracle.Qualify(result, Root, Image, Hash);

    [Fact]
    public void CompleteOneRootModelAndActualCaseOracleUseSameAccountingContract()
    {
        var accounting = Good(); Assert.Equal(AccountingReason.None, Qualify(accounting));
        var owner = new ContainmentOwnerResult("Inspected", true, false, false, false, 0, 233, 29, "Control",
            Milestones: (HelperMilestone)255, ActualHelperExitCode: 0x504f33, HelperProcessId: 20, HelperCreationTime: 200, Accounting: accounting);
        Assert.True(ContainmentCaseOracle.Expected(ContainmentCase.Inspection, owner, true, false, 1, false, Image, Hash));
        Assert.False(ContainmentCaseOracle.Expected(ContainmentCase.Inspection, owner with { Accounting = null }, true, false, 1, false, Image, Hash));
        Assert.False(ContainmentCaseOracle.Expected(ContainmentCase.Inspection, owner, true, true, 1, false, Image, Hash));
    }

    [Theory]
    [InlineData("missing-image")]
    [InlineData("plausible-vendor")]
    [InlineData("same-image")]
    public void ActualTwoMemberShapeNeverBecomesAnAuxiliaryOrLeaf(string variant)
    {
        var good = Good(); var snapshots = good.Snapshots.ToArray(); var snapshot = snapshots[3];
        var extra = RootRow() with { ObservedPid = 30, Identity = new(30, 300), Role = ProcessRole.Unknown,
            ImagePath = variant == "missing-image" ? null : variant == "plausible-vendor" ? @"C:\Windows\plausible.exe" : Image,
            ImageStatus = ImageEvidenceStatus.NotReadUnreviewedImage, ParentPid = null, ParentIdentity = null, Relationship = RelationshipStatus.Unresolved };
        var count = new JobAccountingQuery(true, 2, 2, 0, 0);
        var root = snapshot.Members.Single();
        snapshots[3] = snapshot with { Before = count, After = count, Pids = new(true, 2, 2, 4, 24, [20, 30], 0),
            Members = [root, extra], Ledger = [root, extra] };
        Assert.NotEqual(AccountingReason.None, Qualify(good with { Snapshots = snapshots }));
    }

    [Theory]
    [InlineData("empty-retained")]
    [InlineData("missing-row")]
    [InlineData("omission")]
    [InlineData("wrong-creation")]
    [InlineData("wrong-image")]
    [InlineData("wrong-fingerprint")]
    [InlineData("wrong-parent")]
    [InlineData("same-count-other-identity")]
    [InlineData("unexpected-retained")]
    [InlineData("already-exited")]
    [InlineData("stale-sequence")]
    public void ObserverCoverageCannotBeVacuousOrCountOnly(string changed)
    {
        var result = Good(); var receipts = result.Coverage.ToArray(); var r = receipts[2]; var row = r.Rows[0];
        receipts[2] = changed switch
        {
            "empty-retained" => r with { Retained = [] }, "missing-row" => r with { Rows = [] },
            "omission" => r with { OmissionCount = 1 }, "wrong-creation" => r with { Rows = [row with { ObservedIdentity = new(20, 201) }] },
            "wrong-image" => r with { Rows = [row with { ObservedImagePath = @"C:\wrong.exe" }] },
            "wrong-fingerprint" => r with { Rows = [row with { Sha256 = new('B', 64) }] },
            "wrong-parent" => r with { Rows = [row with { ObservedParentPid = 999 }] },
            "same-count-other-identity" => r with { Retained = [new(21, 200)] },
            "unexpected-retained" => r with { Retained = [Root, new(30, 300)] },
            "already-exited" => r with { Rows = [row with { Wait = ProcessWaitState.Exited }] },
            _ => r with { Sequence = 1 }
        };
        Assert.NotEqual(AccountingReason.None, Qualify(result with { Coverage = receipts }));
    }

    [Theory]
    [InlineData("known-root-only")]
    [InlineData("truncated")]
    [InlineData("failed-query")]
    [InlineData("churn")]
    [InlineData("short-lived-gap")]
    [InlineData("limit-violation")]
    [InlineData("missing-creation")]
    [InlineData("image-unavailable")]
    [InlineData("parent-unresolved")]
    [InlineData("not-retained")]
    public void CompleteInventoryRequiresAllActualQueryIdentityAndRoleEvidence(string changed)
    {
        var result = Good(); var snapshots = result.Snapshots.ToArray(); var s = snapshots[2]; var row = s.Members[0];
        snapshots[2] = changed switch
        {
            "known-root-only" => s with { Kind = InventoryKind.KnownRootOnly },
            "truncated" => s with { Pids = s.Pids with { Assigned = 2 } },
            "failed-query" => s with { Before = s.Before with { Succeeded = false } },
            "churn" => s with { After = s.After with { TotalProcesses = 2 } },
            "short-lived-gap" => s with { Before = s.Before with { TotalProcesses = 2 }, After = s.After with { TotalProcesses = 2 } },
            "limit-violation" => s with { Before = s.Before with { LimitTerminated = 1 }, After = s.After with { LimitTerminated = 1 } },
            "missing-creation" => s with { Members = [row with { Identity = null }] },
            "image-unavailable" => s with { Ledger = [row with { ImageStatus = ImageEvidenceStatus.Unavailable, Sha256 = null }] },
            "parent-unresolved" => s with { Ledger = [row with { Relationship = RelationshipStatus.Unresolved }] },
            _ => s with { Members = [row with { Retained = false }] }
        };
        Assert.NotEqual(AccountingReason.None, Qualify(result with { Snapshots = snapshots }));
    }

    [Theory]
    [InlineData("no-final")]
    [InlineData("not-empty")]
    [InlineData("failed-final")]
    [InlineData("counter-active")]
    [InlineData("unsettled-lifetime")]
    [InlineData("owner-references-held")]
    [InlineData("observer-references-held")]
    [InlineData("final-before-close")]
    [InlineData("missing-terminal")]
    [InlineData("missing-exit")]
    [InlineData("exit-query-failed")]
    [InlineData("wrong-exit")]
    [InlineData("job-not-closed")]
    [InlineData("ipc-undrained")]
    public void CleanupBooleanDoesNotReplaceTerminalCoverageAndFinalEmptyJob(string changed)
    {
        var r = Good(); var final = r.FinalJob!;
        r = changed switch
        {
            "no-final" => r with { FinalJob = null },
            "not-empty" => r with { FinalJob = final with { Snapshot = final.Snapshot with { Pids = new(true, 1, 1, 4, 16, [20], 0) } } },
            "failed-final" => r with { FinalJob = final with { Snapshot = final.Snapshot with { Status = AccountingStatus.Incomplete } } },
            "counter-active" => r with { FinalJob = final with { Snapshot = final.Snapshot with { After = final.Snapshot.After with { ActiveProcesses = 1 } } } },
            "unsettled-lifetime" => r with { FinalJob = final with { Snapshot = final.Snapshot with { After = final.Snapshot.After with { TotalProcesses = 2 } } } },
            "owner-references-held" => r with { FinalJob = final with { OwnerProcessReferencesReleased = false } },
            "observer-references-held" => r with { ObserverTerminal = r.ObserverTerminal! with { AllProcessReferencesReleased = false } },
            "final-before-close" => r with { FinalJob = final with { OwnerReferencesReleasedAt = 2302 } },
            "missing-terminal" => r with { ObserverTerminal = null },
            "missing-exit" => r with { ObserverTerminal = r.ObserverTerminal! with { Exits = [] } },
            "exit-query-failed" => r with { OwnerExits = r.OwnerExits! with { Exits = [Exit(1900) with { ExitQuerySucceeded = false }] } },
            "wrong-exit" => r with { OwnerExits = r.OwnerExits! with { Exits = [Exit(1900) with { ExitCode = 17 }] } },
            "job-not-closed" => r with { Release = r.Release! with { JobClosed = false } },
            _ => r with { OwnerExits = r.OwnerExits! with { IpcDrained = false } }
        };
        Assert.NotEqual(AccountingReason.None, Qualify(r));
    }

    [Theory]
    [InlineData("current-image-vs-ledger")]
    [InlineData("reversed-snapshots")]
    [InlineData("receipt-before-observation")]
    public void CurrentEvidenceCannotBorrowAnOlderValidLedgerOrTimestamp(string changed)
    {
        var result = Good(); var snapshots = result.Snapshots.ToArray(); var coverage = result.Coverage.ToArray();
        if (changed == "current-image-vs-ledger")
            snapshots[2] = snapshots[2] with { Members = [RootRow() with { ImagePath = @"C:\wrong.exe" }] };
        else if (changed == "reversed-snapshots") snapshots[2] = snapshots[2] with { StartedAt = 1 };
        else coverage[2] = coverage[2] with { Timestamp = 1 };
        Assert.NotEqual(AccountingReason.None, Qualify(result with { Snapshots = snapshots, Coverage = coverage }));
    }

    [Fact]
    public void CompleteRecordsDoNotOverrideInspectionDeadlineAndReapBounds()
    {
        var owner = new ContainmentOwnerResult("Inspected", true, false, false, false, 0, 233, 29, "Control",
            Milestones: (HelperMilestone)255, ActualHelperExitCode: 0x504f33, HelperProcessId: 20, HelperCreationTime: 200, Accounting: Good());
        foreach (var invalid in new[] { owner with { DeadlineExpired = true }, owner with { WorkMilliseconds = 20001 }, owner with { ReapMilliseconds = 3001 } })
            Assert.False(ContainmentCaseOracle.Expected(ContainmentCase.Inspection, invalid, true, false, 1, false, Image, Hash));
    }

    [Fact]
    public void StrictAccountingRoundtripPreservesCompleteModelAndRejectsMissingConstructorData()
    {
        var result = Good(); byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(result, AccountingFiles.Json);
        var read = JsonSerializer.Deserialize<ProcessAccountingResult>(bytes, AccountingFiles.Json);
        Assert.Equal(AccountingReason.None, Qualify(read));
        var json = JsonNode.Parse(bytes)!.AsObject(); json.Remove("FinalJob");
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ProcessAccountingResult>(json.ToJsonString(), AccountingFiles.Json));
    }

    [Fact]
    [Trait("Evidence", "SyntheticFilesOnly")]
    public void AtomicAccountingFilesAreBoundedFreshAndStrictWithoutNativeCollection()
    {
        string root = Path.Combine(Path.GetTempPath(), "RoomFlow-R05-accounting-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var value = Good(); AccountingFiles.Write(root, "synthetic", value);
            Assert.False(File.Exists(Path.Combine(root, "synthetic.partial")));
            Assert.Equal(AccountingReason.None, Qualify(AccountingFiles.Read<ProcessAccountingResult>(Path.Combine(root, "synthetic.json"))));
            Assert.Throws<IOException>(() => AccountingFiles.Write(root, "synthetic", value));
            string oversized = Path.Combine(root, "oversized.json"); File.WriteAllText(oversized, new string('x', 32769));
            Assert.Throws<InvalidDataException>(() => AccountingFiles.Read<ProcessAccountingResult>(oversized));
            Assert.Throws<InvalidDataException>(() => AccountingFiles.Write(root, "oversized-write", new string('x', 32769)));
        }
        finally
        {
            string expectedParent = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string resolved = Path.GetFullPath(root);
            Assert.StartsWith(expectedParent, resolved, StringComparison.OrdinalIgnoreCase);
            Directory.Delete(resolved, true); // Only this generated, verified test root.
        }
    }

    [Theory]
    [InlineData(@"\\server\share\program.exe")]
    [InlineData(@"\\?\C:\program.exe")]
    [InlineData(@"\Device\program.exe")]
    [InlineData(@"C:\program.exe:stream")]
    [InlineData("https://example.test/program.exe")]
    [InlineData("relative.exe")]
    public void FingerprintStringGateRejectsRemoteDeviceAndAmbiguousPaths(string path)
        => Assert.False(ProcessAccountingContract.IsLocalImagePath(path));
}
