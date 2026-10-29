using System.Text.Json;
using RoomFlow.AirPlay.Containment;

namespace RoomFlow.AirPlay.OfflineMf;

// Shared by the actual outer observer and pure adversarial tests. Never derives native facts from defaults.
public static class OfflineMfInertOracle
{
    public static bool ValidateOwner(byte[] bytes, OfflineMfRun run, int? ownerCode, OfflineMfRetainedExit[] exits,
        bool replacementDuring, bool replacementAfter, IReadOnlyList<OfflineMfCheckpoint> checkpoints, long expectedFrequency, long ownerExitObservedAt)
    {
        try
        {
            if (bytes.Length is <= 0 or > 65536 || OfflineMfInertContract.DeathPoint(run.Case) is not null) return false;
            using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 12 }); var r = doc.RootElement; OfflineMfInertContract.RejectDuplicateKeys(r);
            string[] keys = ("OwnerSchema OwnerStartedAt Owner StopStatus StopSentAt StopReceipt StopError Run PhysicalCleanupConfirmed IntentionalUncertainty PeersAuthenticatedAt HelloAt DataWriteAt AckReadAt FramesQueued FramesWritten FramesAcknowledged SubmissionUncertain LastPhase PermitIssued PermitIssuedAt CancellationAt Leaf LeafExit LeafExitTime Source Manifest Mode CodecCompleted InertCompleted ResultSucceeded WorkError WorkNativeError CodecErrorStage CodecHresult CodecShutdownHresult CodecErrorCycle CleanupError CleanupNativeError FinalAccountingRejection Reaped OwnershipReleased ExecutionExclusionReleased ExecutionExclusionError ExecutionExclusionHresult AudioQualified ArmedAt FirstStop ReferencesReleasedAt Frequency ResourcesReleasedAt WorkMilliseconds ReapMilliseconds ChildPid ChildCreated PermitBindingSha256 Baseline CreatedJob FinalBefore FinalPids FinalAfter ActualRootExit ActualRootExitTime JobTerminationSucceeded JobTerminationError ReturnedTerminationSucceeded ReturnedTerminationError").Split(' ');
            if (!r.EnumerateObject().Select(x => x.Name).Order().SequenceEqual(keys.Order())) return false;
            var parsedRun = JsonSerializer.Deserialize<OfflineMfRun>(r.GetProperty("Run"), OfflineMfInertContract.Json);
            bool Bool(string key) => r.GetProperty(key).GetBoolean();
            long Tick(string key) => r.GetProperty(key).GetInt64();
            int? Int(string key) => r.GetProperty(key).ValueKind == JsonValueKind.Null ? null : r.GetProperty(key).GetInt32();
            bool Null(string key) => r.GetProperty(key).ValueKind == JsonValueKind.Null;
            bool Hex(string? value, int length) => value is not null && value.Length == length && value.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F' or >= 'a' and <= 'f');
            if (run.Run == Guid.Empty || !Enum.IsDefined(run.Case) || !Hex(run.Source, 40) || !Hex(run.Manifest, 64) ||
                run.Observer.ProcessId <= 0 || run.Observer.CreationTime <= 0 || Int("OwnerSchema") != 2 ||
                !Hex(r.GetProperty("PermitBindingSha256").GetString(), 64)) return false;
            foreach (string key in new[] { "WorkNativeError", "CodecErrorStage", "CodecHresult", "CodecShutdownHresult", "CodecErrorCycle", "ExecutionExclusionHresult" })
                if (!Null(key)) return false; // a qualifying case has no hidden codec/native/exclusion failure
            if (parsedRun != run || r.GetProperty("Source").GetString() != run.Source || r.GetProperty("Manifest").GetString() != run.Manifest || Bool("AudioQualified") ||
                !Bool("PhysicalCleanupConfirmed") || !Null("CleanupError") || Int("CleanupNativeError") != 0 || !Null("FinalAccountingRejection") ||
                !Null("ExecutionExclusionError") || Int("JobTerminationError") != 0 || Int("ReturnedTerminationError") != 0 || !Null("ReturnedTerminationSucceeded")) return false;
            long frequency = Tick("Frequency"), armed = Tick("ArmedAt"), stop = Tick("FirstStop"), refs = Tick("ReferencesReleasedAt"), resources = Tick("ResourcesReleasedAt");
            double work = r.GetProperty("WorkMilliseconds").GetDouble(), reap = r.GetProperty("ReapMilliseconds").GetDouble();
            if (frequency <= 0 || frequency != expectedFrequency || frequency > 10_000_000_000 || armed <= 0 || stop < armed || refs < stop || resources < refs ||
                !double.IsFinite(work) || !double.IsFinite(reap) || work < 0 || work > 20100 || reap < 0 || reap > 3000 ||
                Math.Abs(work - (stop - armed) * 1000.0 / frequency) > .01 || Math.Abs(reap - (resources - stop) * 1000.0 / frequency) > .01) return false;
            if (stop - armed > 20.1 * frequency || resources - stop >= 3 * frequency || resources > ownerExitObservedAt || ownerExitObservedAt - stop >= 3 * frequency) return false;
            var owner = JsonSerializer.Deserialize<InertProcessIdentity>(r.GetProperty("Owner"), OfflineMfInertContract.Json);
            long ownerStarted = Tick("OwnerStartedAt");
            if (owner is null || owner.ProcessId <= 0 || owner.CreationTime <= 0 || owner == run.Observer || owner.CreationTime < run.Observer.CreationTime || ownerStarted <= 0 || ownerStarted > armed ||
                resources - ownerStarted >= 30 * frequency) return false;
            int points = run.Case == OfflineMfCase.StalledControl ? 2 : run.Case == OfflineMfCase.StalledData ? 4 : 3;
            if (checkpoints.Count != points) return false;
            long previous = armed;
            for (int i = 0; i < points; i++)
            {
                var c = checkpoints[i]; OfflineMfInertContract.ValidateCheckpoint(c, run, owner, i, c.At);
                if (c.Frequency != frequency || c.ArmedAt != armed || c.OwnerStartedAt != ownerStarted || c.At < previous || c.At > stop) return false;
                previous = c.At;
            }
            static bool Accounting(JsonElement value, uint total, uint active)
            {
                var q = JsonSerializer.Deserialize<JobAccountingQuery>(value, OfflineMfInertContract.Json);
                return q is not null && q.Succeeded && q.NativeError == 0 && q.TotalProcesses == total && q.ActiveProcesses == active && q.LimitTerminated == 0;
            }
            if (!Accounting(r.GetProperty("Baseline"), 0, 0) || !Accounting(r.GetProperty("CreatedJob"), 1, 1)) return false;
            bool quarantine = run.Case == OfflineMfCase.UncertainCleanup;
            int expectedOwnerExit = run.Case is OfflineMfCase.UncertainCleanup or OfflineMfCase.StalledControl or OfflineMfCase.StalledData or OfflineMfCase.Cancellation or OfflineMfCase.HelperCrash ? 3 : 0;
            if (Bool("IntentionalUncertainty") != quarantine || Bool("Reaped") == quarantine || Bool("OwnershipReleased") == quarantine ||
                Bool("ExecutionExclusionReleased") == quarantine || ownerCode != expectedOwnerExit || quarantine && (!replacementDuring || !replacementAfter)) return false;
            int count = run.Case == OfflineMfCase.RetainedDescendant ? 2 : 1;
            long peers = Tick("PeersAuthenticatedAt"), hello = Tick("HelloAt"), write = Tick("DataWriteAt"), ack = Tick("AckReadAt"), cancel = Tick("CancellationAt");
            if (peers < checkpoints[1].At || peers > stop || (run.Case == OfflineMfCase.StalledControl ? hello != 0 : hello < peers || hello > checkpoints[2].At)) return false;
            if (run.Case == OfflineMfCase.Cancellation ? cancel < checkpoints[2].At || cancel > stop : cancel != 0) return false;
            long permit = Tick("PermitIssuedAt");
            if (run.Case == OfflineMfCase.Codec ? permit < checkpoints[2].At || permit > write : permit != 0) return false;
            if (run.Case is OfflineMfCase.Codec or OfflineMfCase.StalledData)
            {
                int frames = run.Case == OfflineMfCase.Codec ? 8 : 1;
                if (Int("FramesQueued") != frames || Int("FramesWritten") != frames || Int("FramesAcknowledged") != (frames == 8 ? 8 : 0) ||
                    Bool("SubmissionUncertain") != (frames == 1) || write < checkpoints[2].At || write > stop || ack < write || ack > stop ||
                    frames == 1 && write < checkpoints[3].At) return false;
            }
            else if (Int("FramesQueued") != 0 || Int("FramesWritten") != 0 || Int("FramesAcknowledged") != 0 || Bool("SubmissionUncertain") || write != 0 || ack != 0) return false;
            if (OfflineMfStopExchange.Required(run.Case))
            {
                var receipt = JsonSerializer.Deserialize<OfflineMfStopReceipt>(r.GetProperty("StopReceipt"), OfflineMfInertContract.Json);
                if (r.GetProperty("StopStatus").GetString() != "Observed" || !Null("StopError") || receipt is null || receipt.Owner != owner ||
                    receipt.Child != checkpoints[^1].Children[0] || receipt.SentAt != Tick("StopSentAt") || receipt.SentAt < stop ||
                    receipt.StoppedAt < receipt.SentAt || receipt.StoppedAt > refs || receipt.BindingSha256 != r.GetProperty("PermitBindingSha256").GetString() ||
                    !Hex(receipt.PacketSha256, 64)) return false;
            }
            else if (r.GetProperty("StopStatus").GetString() != "NotApplicable" || Tick("StopSentAt") != 0 || !Null("StopReceipt") || !Null("StopError")) return false;
            if (exits.Length != count || exits.Select(x => x.Identity).Distinct().Count() != count ||
                exits.Any(x => x.RetainedAt <= 0 || x.ObservedAt < x.RetainedAt || x.ReleasedAt < x.ObservedAt || x.ExitTime <= x.Identity.CreationTime || x.ObservedAt < ownerExitObservedAt || x.ReleasedAt - stop >= 3 * frequency || x.RetainedAt > stop || x.RetainedAt < checkpoints[0].At)) return false;
            if (exits[0].Identity.ProcessId != Int("ChildPid") || exits[0].Identity.CreationTime != Tick("ChildCreated") ||
                exits[0].Code != Int("ActualRootExit") || exits[0].ExitTime != Tick("ActualRootExitTime")) return false;
            if (exits[0].RetainedAt > checkpoints[1].At || count == 2 && (exits[1].RetainedAt < checkpoints[2].At || exits[1].Identity.CreationTime < exits[0].Identity.CreationTime)) return false;
            if (!checkpoints[^1].Children.SequenceEqual(exits.Select(x => x.Identity)) || exits.Any(x => x.Identity == owner || x.Identity == run.Observer)) return false;
            if (count == 1 && (!Null("Leaf") || !Null("LeafExit") || !Null("LeafExitTime"))) return false;
            if (count == 2)
            {
                var leaf = JsonSerializer.Deserialize<Containment.InertProcessIdentity>(r.GetProperty("Leaf"), OfflineMfInertContract.Json);
                if (leaf != exits[1].Identity || Int("LeafExit") != exits[1].Code || Tick("LeafExitTime") != exits[1].ExitTime) return false;
            }
            var before = JsonSerializer.Deserialize<Containment.JobAccountingQuery>(r.GetProperty("FinalBefore"), OfflineMfInertContract.Json);
            var pids = JsonSerializer.Deserialize<Containment.JobPidQuery>(r.GetProperty("FinalPids"), OfflineMfInertContract.Json);
            var after = JsonSerializer.Deserialize<Containment.JobAccountingQuery>(r.GetProperty("FinalAfter"), OfflineMfInertContract.Json);
            if (before is null || pids is null || pids.Pids is null || pids.ReturnedBytes > 40 || after is null || OfflineMfCleanup.FinalEmpty(before, pids, after, (uint)count) is not null) return false;
            if (!Null("JobTerminationSucceeded") && !Bool("JobTerminationSucceeded")) return false;
            bool killed = !Null("JobTerminationSucceeded") && Bool("JobTerminationSucceeded");
            bool clean = Null("WorkError");
            if (!clean)
            {
                string? error = r.GetProperty("WorkError").GetString();
                if (run.Case == OfflineMfCase.HelperCrash ? error != "EndOfStreamException" : error is not ("OperationCanceledException" or "TaskCanceledException")) return false;
            }
            string? phase = r.GetProperty("LastPhase").GetString();
            if (phase != checkpoints[^1].Phase) return false;
            bool completed = run.Case is OfflineMfCase.Codec or OfflineMfCase.CleanPrePermit or OfflineMfCase.UncertainCleanup or OfflineMfCase.RetainedDescendant;
            bool result = !quarantine && clean && !killed && exits[0].Code == 0 && completed && work <= 20000;
            if (Bool("CodecCompleted") != (run.Case == OfflineMfCase.Codec) || Bool("InertCompleted") != (completed && run.Case != OfflineMfCase.Codec) ||
                Bool("ResultSucceeded") != result) return false;
            if (run.Case != OfflineMfCase.Codec && (Bool("PermitIssued") || Bool("CodecCompleted") || r.GetProperty("Mode").GetString() != "OfflineMfInert")) return false;
            if (run.Case == OfflineMfCase.Codec && (Bool("InertCompleted") || r.GetProperty("Mode").GetString() != "OfflineMf")) return false;
            return run.Case switch
            {
                OfflineMfCase.Codec => phase == "pre-permit" && Bool("ResultSucceeded") && Bool("CodecCompleted") && Bool("PermitIssued") && clean && !killed && exits[0].Code == 0,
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
