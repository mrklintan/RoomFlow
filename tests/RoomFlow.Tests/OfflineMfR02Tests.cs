using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using RoomFlow.AirPlay.Containment;
using RoomFlow.AirPlay.OfflineMf;

namespace RoomFlow.Tests;

// Synthetic originals and the SAME admission/oracle called by the dormant owner/observer.
public sealed class OfflineMfR02Tests
{
    [Theory]
    [InlineData(0, null)] [InlineData(1, null)] [InlineData(2, null)]
    [InlineData(0, -2147467259)] [InlineData(1, -2147467259)] [InlineData(2, -2147467259)]
    public void FailedCycleMetricsAndIndependentShutdownRemainBoundAndUnqualified(int index, int? shutdown)
    {
        var cycle = OfflineMfReportFixture.Cycle(index); cycle["leftCorrelation"] = 0d; cycle["candidateCriteriaPassed"] = false;
        var report = new Dictionary<string, object?> { ["version"] = 2, ["mode"] = "OfflineMf", ["source"] = OfflineMfReportFixture.Source,
            ["codecSucceeded"] = false, ["cycle"] = index, ["errorStage"] = "Metrics", ["hresult"] = null,
            ["shutdownHresult"] = shutdown, ["failedCycleMetrics"] = cycle, ["audioQualified"] = false };
        byte[] Bytes() => JsonSerializer.SerializeToUtf8Bytes(report);
        var failure = Assert.Throws<OfflineMfCodecException>(() => OfflineMfMeasurements.Validate(Bytes(), OfflineMfReportFixture.Source, 122880));
        Assert.Equal(index, failure.CycleIndex); Assert.Equal(shutdown, failure.ShutdownHresult); Assert.Null(failure.NativeHresult);
        Assert.Equal(JsonSerializer.Serialize(cycle), failure.FailedCycleMetrics);
        foreach (var mutate in new Action[] { () => cycle["cycle"] = (index + 1) % 3, () => cycle.Remove("decodedFrames"),
            () => report["failedCycleMetrics"] = null, () => report["hresult"] = -1 })
        {
            var saved = JsonSerializer.Serialize(report); mutate();
            Assert.Throws<InvalidDataException>(() => OfflineMfMeasurements.Validate(Bytes(), OfflineMfReportFixture.Source, 122880));
            report = JsonSerializer.Deserialize<Dictionary<string, object?>>(saved)!;
            // Restore the strongly typed metrics used by the next mutation.
            cycle = OfflineMfReportFixture.Cycle(index); cycle["leftCorrelation"] = 0d; cycle["candidateCriteriaPassed"] = false; report["failedCycleMetrics"] = cycle;
        }
    }

    [Fact]
    public void FailureLabelCannotReplacePassingMetricsOrHideMalformedFailureOriginal()
    {
        var report = new { version = 2, mode = "OfflineMf", source = OfflineMfReportFixture.Source, codecSucceeded = false,
            cycle = 0, errorStage = "Metrics", hresult = (int?)null, shutdownHresult = (int?)null,
            failedCycleMetrics = OfflineMfReportFixture.Cycle(0), audioQualified = false };
        Assert.Throws<InvalidDataException>(() => OfflineMfMeasurements.Validate(JsonSerializer.SerializeToUtf8Bytes(report), OfflineMfReportFixture.Source, 122880));
    }

    private static readonly InertProcessIdentity Owner = new(20, 200), Root = new(30, 300), Leaf = new(40, 400);
    private static OfflineMfRun Run(OfflineMfCase value) => new(Guid.Parse("10000000-0000-0000-0000-000000000001"), value, new('B', 40), new('C', 64), new(10, 100));
    private static OfflineMfCheckpoint Point(OfflineMfCase value, int sequence)
    {
        string phase = new[] { "after-creation", "before-resume", "pre-permit", "data-write" }[sequence];
        int count = OfflineMfInertContract.Children(value, phase); var children = count == 2 ? new[] { Root, Leaf } : [Root];
        var account = new JobAccountingQuery(true, (uint)count, (uint)count, 0, 0);
        return new(Run(value), sequence, phase, Owner, children, 1100, 1000, 900, 1000, 0, false, account,
            new(true, (uint)count, (uint)count, 4, (uint)(8 + count * 8), children.Select(x => x.ProcessId).ToArray(), 0), account);
    }

    [Fact]
    public void AllFrozenInertCasesUseCompleteFreshIdentityBoundCheckpointsBeforeAnyNativePermit()
    {
        foreach (var value in Enum.GetValues<OfflineMfCase>())
        {
            for (int sequence = 0; sequence < 3; sequence++)
            {
                var c = Point(value, sequence);
                OfflineMfInertContract.ValidateCheckpoint(c, Run(value), Owner, sequence, 1150);
                var negatives = new[] { c with { Run = Run(value) with { Run = Guid.NewGuid() } }, c with { Sequence = 9 }, c with { Owner = Root },
                    c with { At = 0 }, c with { At = 1200 }, c with { At = 1 }, c with { FirstStop = 1001 }, c with { PermitIssued = true },
                    c with { Children = [] }, c with { Children = [Root, Root] }, c with { Pids = c.Pids with { Pids = [999] } },
                    c with { Before = c.Before with { Succeeded = false, NativeError = 5 } }, c with { After = c.After with { TotalProcesses = 3 } },
                    c with { Pids = c.Pids with { ReturnedBytes = 0 } }, c with { ArmedAt = 899 } };
                foreach (var bad in negatives) Assert.Throws<InvalidDataException>(() => OfflineMfInertContract.ValidateCheckpoint(bad, Run(value), Owner, sequence, 1150));
                Assert.Throws<InvalidDataException>(() => OfflineMfInertContract.ValidateCheckpoint(c, Run(value), Owner, sequence, 1701));
            }
        }
        Assert.Null(OfflineMfInertContract.DeathPoint(OfflineMfCase.Codec));
        Assert.Equal("after-creation", OfflineMfInertContract.DeathPoint(OfflineMfCase.OwnerDeathAfterCreation));
        Assert.Equal("before-resume", OfflineMfInertContract.DeathPoint(OfflineMfCase.OwnerDeathBeforeResume));
        Assert.Equal("pre-permit", OfflineMfInertContract.DeathPoint(OfflineMfCase.OwnerDeathPrePermit));
    }

    [Theory]
    [InlineData(OfflineMfCase.Codec)] [InlineData(OfflineMfCase.CleanPrePermit)] [InlineData(OfflineMfCase.StalledControl)]
    [InlineData(OfflineMfCase.StalledData)] [InlineData(OfflineMfCase.Cancellation)] [InlineData(OfflineMfCase.HelperCrash)]
    [InlineData(OfflineMfCase.RetainedDescendant)] [InlineData(OfflineMfCase.UncertainCleanup)]
    public void ActualObserverOracleRejectsMissingDefaultedAndContradictoryOutcomes(OfflineMfCase value)
    {
        var run = Run(value); bool quarantine = value == OfflineMfCase.UncertainCleanup;
        bool deadline = value is OfflineMfCase.StalledControl or OfflineMfCase.StalledData;
        bool killed = deadline || value == OfflineMfCase.RetainedDescendant;
        int exit = killed ? 0x504f33 : value == OfflineMfCase.HelperCrash ? 17 : 0;
        long stop = deadline ? 21000 : 1200; int count = value == OfflineMfCase.RetainedDescendant ? 2 : 1;
        var exits = new List<OfflineMfRetainedExit> { new(Root, 1055, stop + 30, exit, 10000, stop + 40) };
        if (count == 2) exits.Add(new(Leaf, 1125, stop + 30, exit, 10000, stop + 40));
        var r = new Dictionary<string, object?> { ["Run"] = run, ["Source"] = run.Source, ["Manifest"] = run.Manifest, ["AudioQualified"] = false,
            ["PhysicalCleanupConfirmed"] = true, ["CleanupError"] = null, ["CleanupNativeError"] = 0, ["FinalAccountingRejection"] = null,
            ["ExecutionExclusionError"] = null, ["JobTerminationError"] = 0, ["ReturnedTerminationError"] = 0, ["ReturnedTerminationSucceeded"] = null,
            ["Frequency"] = 1000, ["ArmedAt"] = 1000, ["FirstStop"] = stop, ["ReferencesReleasedAt"] = stop + 10, ["ResourcesReleasedAt"] = stop + 20,
            ["WorkMilliseconds"] = (double)(stop - 1000), ["ReapMilliseconds"] = 20d, ["IntentionalUncertainty"] = quarantine,
            ["Reaped"] = !quarantine, ["OwnershipReleased"] = !quarantine, ["ExecutionExclusionReleased"] = !quarantine,
            ["ChildPid"] = Root.ProcessId, ["ChildCreated"] = Root.CreationTime, ["ActualRootExit"] = exit, ["ActualRootExitTime"] = 10000,
            ["Leaf"] = count == 2 ? Leaf : null, ["LeafExit"] = count == 2 ? exit : null, ["LeafExitTime"] = count == 2 ? 10000 : null,
            ["FinalBefore"] = new JobAccountingQuery(true, (uint)count, 0, 0, 0), ["FinalAfter"] = new JobAccountingQuery(true, (uint)count, 0, 0, 0),
            ["FinalPids"] = new JobPidQuery(true, 0, 0, 4, 8, [], 0), ["JobTerminationSucceeded"] = killed ? true : null,
            ["WorkError"] = deadline ? "OperationCanceledException" : value == OfflineMfCase.Cancellation ? "OperationCanceledException" : value == OfflineMfCase.HelperCrash ? "EndOfStreamException" : null,
            ["LastPhase"] = value == OfflineMfCase.StalledControl ? "before-resume" : value == OfflineMfCase.StalledData ? "data-write" : "pre-permit",
            ["Mode"] = value == OfflineMfCase.Codec ? "OfflineMf" : "OfflineMfInert",
            ["PermitIssued"] = value == OfflineMfCase.Codec, ["CodecCompleted"] = value == OfflineMfCase.Codec,
            ["InertCompleted"] = value is OfflineMfCase.CleanPrePermit or OfflineMfCase.UncertainCleanup or OfflineMfCase.RetainedDescendant,
            ["ResultSucceeded"] = value is OfflineMfCase.Codec or OfflineMfCase.CleanPrePermit, ["CancellationAt"] = value == OfflineMfCase.Cancellation ? 1200 : 0,
            ["PeersAuthenticatedAt"] = 1100, ["HelloAt"] = value == OfflineMfCase.StalledControl ? 0 : 1110,
            ["FramesQueued"] = value == OfflineMfCase.Codec ? 8 : value == OfflineMfCase.StalledData ? 1 : 0, ["FramesWritten"] = value == OfflineMfCase.Codec ? 8 : value == OfflineMfCase.StalledData ? 1 : 0, ["FramesAcknowledged"] = value == OfflineMfCase.Codec ? 8 : 0, ["SubmissionUncertain"] = value == OfflineMfCase.StalledData, ["DataWriteAt"] = value is OfflineMfCase.Codec or OfflineMfCase.StalledData ? 1140 : 0, ["AckReadAt"] = value is OfflineMfCase.Codec or OfflineMfCase.StalledData ? 1150 : 0 };
        var points = Enumerable.Range(0, value == OfflineMfCase.StalledControl ? 2 : value == OfflineMfCase.StalledData ? 4 : 3)
            .Select(i => Point(value, i) with { At = new long[] { 1050, 1060, 1120, 1130 }[i] }).ToArray();
        r["PermitIssuedAt"] = value == OfflineMfCase.Codec ? 1130 : 0; r["OwnerSchema"] = 2; r["OwnerStartedAt"] = 900; r["Owner"] = Owner;
        r["Baseline"] = new JobAccountingQuery(true, 0, 0, 0, 0); r["CreatedJob"] = new JobAccountingQuery(true, 1, 1, 0, 0);
        foreach (string key in new[] { "WorkNativeError", "CodecErrorStage", "CodecHresult", "CodecShutdownHresult", "CodecErrorCycle", "ExecutionExclusionHresult", "StopError" }) r[key] = null;
        r["PermitBindingSha256"] = new string('D', 64);
        bool stopRequired = OfflineMfStopExchange.Required(value);
        r["StopStatus"] = stopRequired ? "Observed" : "NotApplicable"; r["StopSentAt"] = stopRequired ? stop + 1 : 0;
        r["StopReceipt"] = stopRequired ? new OfflineMfStopReceipt(stop + 1, stop + 2, Root, Owner, new('D', 64), new('E', 64)) : null;
        int ownerExit = quarantine || deadline || value is OfflineMfCase.Cancellation or OfflineMfCase.HelperCrash ? 3 : 0;
        bool Check(byte[] bytes) => OfflineMfInertOracle.ValidateOwner(bytes, run, ownerExit, exits.ToArray(), quarantine, quarantine, points, 1000, stop + 25);
        var good = JsonSerializer.SerializeToUtf8Bytes(r, OfflineMfInertContract.Json); Assert.True(Check(good));
        // Frozen mf-r03 counterexamples plus all legitimate terminal boundaries. Use the real raw oracle.
        foreach (string? phase in new string?[] { null, "", "before-resume", "after-creation", "data-write", "unexpected", "pre-permit" })
        {
            var original = JsonNode.Parse(good)!.AsObject(); original["LastPhase"] = phase;
            Assert.Equal(phase == points[^1].Phase, Check(Encoding.UTF8.GetBytes(original.ToJsonString())));
            var changedPoints = points.ToArray(); changedPoints[^1] = changedPoints[^1] with { Phase = phase! };
            // A matching result label cannot repair a checkpoint contradicting its retained sequence.
            var rawPoints = JsonSerializer.SerializeToUtf8Bytes(changedPoints, OfflineMfInertContract.Json);
            var retainedPoints = JsonSerializer.Deserialize<OfflineMfCheckpoint[]>(rawPoints, OfflineMfInertContract.Json)!;
            Assert.Equal(phase == points[^1].Phase, OfflineMfInertOracle.ValidateOwner(
                Encoding.UTF8.GetBytes(original.ToJsonString()), run, ownerExit, exits.ToArray(), quarantine, quarantine, retainedPoints, 1000, stop + 25));
            Assert.Equal(phase == points[^1].Phase, OfflineMfInertOracle.ValidateOwner(
                good, run, ownerExit, exits.ToArray(), quarantine, quarantine, retainedPoints, 1000, stop + 25));
        }
        foreach (string key in r.Keys.ToArray())
        {
            var bad = JsonNode.Parse(good)!.AsObject(); bad.Remove(key); Assert.False(Check(Encoding.UTF8.GetBytes(bad.ToJsonString())));
        }
        foreach (var change in new (string, object?)[] { ("WorkError", "UnrecognizedFailure"), ("ChildCreated", 301), ("Owner", Root), ("OwnerStartedAt", 1100),
            ("PermitIssuedAt", stop + 100000), ("CancellationAt", stop + 100000), ("StopReceipt", null),
            ("StopReceipt", new OfflineMfStopReceipt(stop + 1, stop + 11, Root, Owner, new('D', 64), new('E', 64))),
            ("StopReceipt", new OfflineMfStopReceipt(stop + 1, stop + 2, Leaf, Owner, new('D', 64), new('E', 64))),
            ("StopReceipt", new OfflineMfStopReceipt(stop + 1, stop + 2, Root, Owner, new('A', 64), new('E', 64))),
            ("UnknownObservation", true), ("Baseline", new JobAccountingQuery(false, 99, 99, 99, 5)),
            ("CreatedJob", new JobAccountingQuery(true, 1, 0, 0, 0)), ("ResultSucceeded", !(bool)r["ResultSucceeded"]!),
            ("HelloAt", stop + 100000), ("PeersAuthenticatedAt", stop + 100000), ("DataWriteAt", stop + 100000), ("AckReadAt", stop + 100001),
            ("StopStatus", "Unavailable"), ("StopReceipt", new OfflineMfStopReceipt(stop - 1, stop, Root, Owner, new('D', 64), new('E', 64))),
            ("Frequency", 0), ("AudioQualified", true), ("PhysicalCleanupConfirmed", false), ("ActualRootExit", 99),
            ("JobTerminationSucceeded", false), ("ReapMilliseconds", 3001), ("FinalPids", new JobPidQuery(true, 1, 1, 4, 16, [30], 0)) })
        {
            if (change.Item1 == "StopReceipt" && change.Item2 is null && !stopRequired) continue;
            var bad = new Dictionary<string, object?>(r) { [change.Item1] = change.Item2 };
            Assert.False(Check(JsonSerializer.SerializeToUtf8Bytes(bad, OfflineMfInertContract.Json)));
        }
        foreach (string record in new[] { "Run", "Owner", "Baseline", "CreatedJob", "FinalBefore", "FinalPids", "FinalAfter" })
        {
            var original = JsonNode.Parse(good)!.AsObject();
            foreach (string field in original[record]!.AsObject().Select(x => x.Key).ToArray())
            {
                var bad = JsonNode.Parse(good)!.AsObject(); bad[record]!.AsObject().Remove(field);
                Assert.False(Check(Encoding.UTF8.GetBytes(bad.ToJsonString())));
            }
            original[record]!["UnknownObservation"] = true;
            Assert.False(Check(Encoding.UTF8.GetBytes(original.ToJsonString())));
        }
        Assert.False(OfflineMfInertOracle.ValidateOwner(good, run, ownerExit, [], quarantine, quarantine, points, 1000, stop + 25));
        if (quarantine) Assert.False(OfflineMfInertOracle.ValidateOwner(good, run, 3, exits.ToArray(), true, false, points, 1000, stop + 25));
    }
}
