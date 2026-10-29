using System.Text.Json;

namespace RoomFlow.AirPlay.OfflineMf;

// Shared by the actual outer observer and pure adversarial tests. Never derives native facts from defaults.
public static class OfflineMfInertOracle
{
    public static bool ValidateOwner(byte[] bytes, OfflineMfRun run, int? ownerCode, OfflineMfRetainedExit[] exits,
        bool replacementDuring, bool replacementAfter)
    {
        try
        {
            if (bytes.Length is <= 0 or > 65536 || OfflineMfInertContract.DeathPoint(run.Case) is not null) return false;
            using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 12 }); var r = doc.RootElement; OfflineMfInertContract.RejectDuplicateKeys(r);
            var parsedRun = JsonSerializer.Deserialize<OfflineMfRun>(r.GetProperty("Run"), OfflineMfInertContract.Json);
            bool Bool(string key) => r.GetProperty(key).GetBoolean();
            long Tick(string key) => r.GetProperty(key).GetInt64();
            int? Int(string key) => r.GetProperty(key).ValueKind == JsonValueKind.Null ? null : r.GetProperty(key).GetInt32();
            bool Null(string key) => r.GetProperty(key).ValueKind == JsonValueKind.Null;
            if (parsedRun != run || r.GetProperty("Source").GetString() != run.Source || r.GetProperty("Manifest").GetString() != run.Manifest || Bool("AudioQualified") ||
                !Bool("PhysicalCleanupConfirmed") || !Null("CleanupError") || Int("CleanupNativeError") != 0 || !Null("FinalAccountingRejection") ||
                !Null("ExecutionExclusionError") || Int("JobTerminationError") != 0 || Int("ReturnedTerminationError") != 0 || !Null("ReturnedTerminationSucceeded")) return false;
            long frequency = Tick("Frequency"), armed = Tick("ArmedAt"), stop = Tick("FirstStop"), refs = Tick("ReferencesReleasedAt"), resources = Tick("ResourcesReleasedAt");
            double work = r.GetProperty("WorkMilliseconds").GetDouble(), reap = r.GetProperty("ReapMilliseconds").GetDouble();
            if (frequency <= 0 || armed <= 0 || stop < armed || refs < stop || resources < refs ||
                !double.IsFinite(work) || !double.IsFinite(reap) || work < 0 || work > 20100 || reap < 0 || reap > 3000 ||
                Math.Abs(work - (stop - armed) * 1000.0 / frequency) > .01 || Math.Abs(reap - (resources - stop) * 1000.0 / frequency) > .01) return false;
            bool quarantine = run.Case == OfflineMfCase.UncertainCleanup;
            int expectedOwnerExit = run.Case is OfflineMfCase.UncertainCleanup or OfflineMfCase.StalledControl or OfflineMfCase.StalledData or OfflineMfCase.Cancellation or OfflineMfCase.HelperCrash ? 3 : 0;
            if (Bool("IntentionalUncertainty") != quarantine || Bool("Reaped") == quarantine || Bool("OwnershipReleased") == quarantine ||
                Bool("ExecutionExclusionReleased") == quarantine || ownerCode != expectedOwnerExit || quarantine && (!replacementDuring || !replacementAfter)) return false;
            int count = run.Case == OfflineMfCase.RetainedDescendant ? 2 : 1;
            if (Tick("PeersAuthenticatedAt") < armed || (run.Case == OfflineMfCase.StalledControl ? Tick("HelloAt") != 0 : Tick("HelloAt") < Tick("PeersAuthenticatedAt"))) return false;
            if (exits.Length != count || exits.Select(x => x.Identity).Distinct().Count() != count ||
                exits.Any(x => x.RetainedAt <= 0 || x.ObservedAt < x.RetainedAt || x.ReleasedAt < x.ObservedAt || x.ExitTime <= x.Identity.CreationTime)) return false;
            if (exits[0].Identity.ProcessId != Int("ChildPid") || exits[0].Identity.CreationTime != Tick("ChildCreated") ||
                exits[0].Code != Int("ActualRootExit") || exits[0].ExitTime != Tick("ActualRootExitTime")) return false;
            if (count == 2)
            {
                var leaf = JsonSerializer.Deserialize<Containment.InertProcessIdentity>(r.GetProperty("Leaf"), OfflineMfInertContract.Json);
                if (leaf != exits[1].Identity || Int("LeafExit") != exits[1].Code || Tick("LeafExitTime") != exits[1].ExitTime) return false;
            }
            var before = JsonSerializer.Deserialize<Containment.JobAccountingQuery>(r.GetProperty("FinalBefore"), OfflineMfInertContract.Json);
            var pids = JsonSerializer.Deserialize<Containment.JobPidQuery>(r.GetProperty("FinalPids"), OfflineMfInertContract.Json);
            var after = JsonSerializer.Deserialize<Containment.JobAccountingQuery>(r.GetProperty("FinalAfter"), OfflineMfInertContract.Json);
            if (before is null || pids is null || after is null || OfflineMfCleanup.FinalEmpty(before, pids, after, (uint)count) is not null) return false;
            if (!Null("JobTerminationSucceeded") && !Bool("JobTerminationSucceeded")) return false;
            bool killed = !Null("JobTerminationSucceeded") && Bool("JobTerminationSucceeded");
            bool clean = Null("WorkError"); string? phase = r.GetProperty("LastPhase").GetString();
            if (run.Case != OfflineMfCase.Codec && (Bool("PermitIssued") || Bool("CodecCompleted") || r.GetProperty("Mode").GetString() != "OfflineMfInert")) return false;
            if (run.Case == OfflineMfCase.Codec && (Bool("InertCompleted") || r.GetProperty("Mode").GetString() != "OfflineMf")) return false;
            return run.Case switch
            {
                OfflineMfCase.Codec => Bool("ResultSucceeded") && Bool("CodecCompleted") && Bool("PermitIssued") && clean && !killed && exits[0].Code == 0,
                OfflineMfCase.CleanPrePermit or OfflineMfCase.UncertainCleanup => phase == "pre-permit" && Bool("InertCompleted") && clean && !killed && exits[0].Code == 0,
                OfflineMfCase.StalledControl => phase == "before-resume" && !Bool("CodecCompleted") && !clean && killed && work >= 20000 && exits[0].Code == 0x504f33,
                OfflineMfCase.StalledData => phase == "data-write" && Int("FramesQueued") == 1 && Int("FramesWritten") == 1 && Int("FramesAcknowledged") == 0 && Bool("SubmissionUncertain") && Tick("AckReadAt") >= Tick("DataWriteAt") && Tick("DataWriteAt") >= Tick("HelloAt") && !Bool("CodecCompleted") && !clean && killed && work >= 20000 && exits[0].Code == 0x504f33,
                OfflineMfCase.Cancellation => phase == "pre-permit" && !clean && Tick("CancellationAt") >= armed && Tick("CancellationAt") <= stop && work < 20000 &&
                    exits[0].Code == (killed ? 0x504f33 : 0),
                OfflineMfCase.HelperCrash => phase == "pre-permit" && !clean && !killed && exits[0].Code == 17,
                OfflineMfCase.RetainedDescendant => phase == "pre-permit" && clean && killed && exits.All(x => x.Code == 0x504f33),
                _ => false
            };
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or OverflowException or InvalidDataException)
        { return false; }
    }
}
