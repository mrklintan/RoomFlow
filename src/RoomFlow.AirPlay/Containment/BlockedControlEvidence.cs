using RoomFlow.AirPlay.Helper;

namespace RoomFlow.AirPlay.Containment;

public enum StopTrigger { ExplicitStop, CallerCancellation, CancellationInjection, WorkDeadline }
public sealed record FirstStop(StopTrigger Trigger, long Timestamp);
public sealed record BlockedHelperEntry(AccountingBinding Binding, InertProcessIdentity Root,
    long InspectValidatedAt, long BlockEnteredAt, int BlockMilliseconds);
public sealed record BlockedControlTrace(AccountingBinding Binding, long Frequency, long ArmedAt, long WorkDueAt,
    long InspectWriteStartedAt, long InspectWrittenAt, long CancellationScheduledAt, long CancellationDueAt,
    long CancellationFiredAt, FirstStop? First, long TerminationLatch, BlockedHelperEntry? Helper, long IoDrainedAt = 0, long CancellationTimerDrainedAt = 0);

// Pure monotonic state shared by the real independent watchdog/timer and synthetic race tests.
// No file, mapping, process or timer is created here; the winning trigger is immutable.
public sealed class BlockedStopState(long armedAt, long frequency)
{
    private FirstStop? _first;
    private long _writeStarted, _written, _scheduled, _fired;
    public FirstStop? First => Volatile.Read(ref _first);
    public long WorkDueAt { get; } = checked(armedAt + 20 * frequency);
    public long CancellationDueAt => checked(Interlocked.Read(ref _written) + frequency / 2);
    public void RecordInspectWrite(long started, long written)
    {
        Interlocked.CompareExchange(ref _writeStarted, started, 0);
        Interlocked.CompareExchange(ref _written, written, 0);
    }
    public void ScheduleCancellation(long now) => Interlocked.CompareExchange(ref _scheduled, now, 0);
    public void RecordCancellationFire(long now) => Interlocked.CompareExchange(ref _fired, now, 0);
    public bool TryStop(StopTrigger trigger, long now) => Interlocked.CompareExchange(ref _first, new(trigger, now), null) is null;
    public BlockedControlTrace Trace(AccountingBinding binding, BlockedHelperEntry? helper, long latch, long ioDrainedAt, long timerDrainedAt) => new(binding,
        frequency, armedAt, WorkDueAt, Interlocked.Read(ref _writeStarted), Interlocked.Read(ref _written),
        Interlocked.Read(ref _scheduled), Interlocked.Read(ref _scheduled) == 0 ? 0 : CancellationDueAt,
        Interlocked.Read(ref _fired), First, latch, helper, ioDrainedAt, timerDrainedAt);
}

public static class BlockedControlOracle
{
    private static double Seconds(long ticks, long frequency) => ticks / (double)frequency;
    public static bool Valid(ProcessAccountingResult result, InertProcessIdentity root)
    {
        var t = result.BlockedControl;
        if (result.Snapshots.Length != 4 || result.Coverage.Length != 4 || result.FinalJob is null) return false;
        if (result.Snapshots[0].Ledger.Length != 0 || result.Snapshots[0].After.TotalProcesses != 0 ||
            result.FinalJob.Reason != AccountingReason.None ||
            result.Snapshots.Append(result.FinalJob.Snapshot).Any(s => s.Before.NativeError != 0 ||
                s.Pids.NativeError != 0 || s.After.NativeError != 0 ||
                s.Members.Concat(s.Ledger).Any(row => row.NativeError != 0)) ||
            result.Coverage.Any(c => c.Rows.Any(row => row.NativeError != 0))) return false;
        if (t is null || t.First is not { } stop || t.Helper is not { } helper ||
            !ContainmentCasePolicy.ValidRequest(result.Binding.Request) || result.Binding.Request.Case == "Inspection" ||
            t.Binding != result.Binding || helper.Binding != result.Binding || helper.Root != root ||
            t.Frequency <= 0 || t.ArmedAt <= 0 || t.ArmedAt > long.MaxValue - 20 * (double)t.Frequency ||
            t.WorkDueAt != t.ArmedAt + 20 * t.Frequency || result.Launch is not { } launch ||
            t.ArmedAt > launch.StartedAt || t.InspectWriteStartedAt < result.Coverage[^1].Timestamp ||
            t.InspectWrittenAt < t.InspectWriteStartedAt || helper.InspectValidatedAt < t.InspectWriteStartedAt ||
            helper.BlockEnteredAt < helper.InspectValidatedAt || helper.BlockMilliseconds != 30000 ||
            helper.BlockEnteredAt >= stop.Timestamp || stop.Timestamp <= t.InspectWrittenAt ||
            t.TerminationLatch != stop.Timestamp || result.Snapshots.Any(s => s.Frequency != t.Frequency) ||
            result.Release is not { } release || release.Timestamp < stop.Timestamp ||
            Seconds(release.Timestamp - stop.Timestamp, t.Frequency) > 3 ||
            result.OwnerExits is not { } owner || result.ObserverTerminal is not { } observer ||
            owner.Timestamp < stop.Timestamp || t.IoDrainedAt < stop.Timestamp || t.IoDrainedAt > owner.Timestamp ||
            owner.Exits.Any(e => e.Timestamp < stop.Timestamp || e.NativeError != 0) ||
            observer.Exits.Any(e => e.Timestamp < stop.Timestamp || e.NativeError != 0) ||
            owner.Exits.Length != 1 || observer.Exits.Length != 1 ||
            owner.Exits[0].ExitCode != observer.Exits[0].ExitCode || owner.Exits[0].ExitTime != observer.Exits[0].ExitTime ||
            observer.Timestamp < owner.Timestamp || Seconds(observer.Timestamp - owner.Timestamp, t.Frequency) > .5)
            return false;
        long ack = 0;
        for (int i = 0; i < result.Snapshots.Length; i++)
        {
            if (i > 0 && result.Snapshots[i].StartedAt < result.Coverage[i - 1].Timestamp) return false;
            long elapsed = result.Coverage[i].Timestamp - result.Snapshots[i].EndedAt;
            if (elapsed < 0 || Seconds(elapsed, t.Frequency) > 1) return false;
            ack += elapsed;
        }
        ack += observer.Timestamp - owner.Timestamp;
        if (Seconds(ack, t.Frequency) > 2 || result.FinalJob!.Snapshot.StartedAt < stop.Timestamp) return false;
        if (result.Binding.Request.Case == "Cancellation")
            return stop.Trigger == StopTrigger.CancellationInjection && t.CancellationScheduledAt >= t.InspectWrittenAt &&
                t.CancellationScheduledAt <= t.CancellationDueAt && t.CancellationDueAt == t.InspectWrittenAt + t.Frequency / 2 &&
                t.CancellationFiredAt >= t.CancellationDueAt && t.CancellationFiredAt <= stop.Timestamp &&
                stop.Timestamp < t.WorkDueAt && t.CancellationTimerDrainedAt >= t.CancellationFiredAt &&
                t.CancellationTimerDrainedAt <= owner.Timestamp;
        return stop.Trigger == StopTrigger.WorkDeadline && t.CancellationScheduledAt == 0 && t.CancellationDueAt == 0 &&
            t.CancellationFiredAt == 0 && t.CancellationTimerDrainedAt == 0 && stop.Timestamp >= t.WorkDueAt &&
            Seconds(stop.Timestamp - t.ArmedAt, t.Frequency) is >= 19.5 and <= 20.5;
    }

    public static bool Expected(ContainmentCase fault, ContainmentOwnerResult r, string? image, string? hash)
    {
        const HelperMilestone required = HelperMilestone.PeerFactsChecked | HelperMilestone.ClientPrefixRead |
            HelperMilestone.SidVerified | HelperMilestone.HelloSent | HelperMilestone.HelloAccepted |
            HelperMilestone.InspectSent | HelperMilestone.RootExited;
        if (fault is not (ContainmentCase.Cancellation or ContainmentCase.Deadline) || image is null || hash is null ||
            r.Accounting is not { } a || a.Binding.Request.Case != fault.ToString() || r.Stage != "Control" ||
            (r.Milestones & required) != required || (r.Milestones & HelperMilestone.InspectAccepted) != 0 ||
            r.ActualHelperExitCode != 0x504f33 || r.FailureReason != HelperRejectionReason.None || r.NativeError != 0 ||
            r.PrimaryAccountingRejection is not null || r.SecondaryAccountingRejection is not null ||
            r.AccountingFailureReason != AccountingReason.None || r.QuarantineObserved ||
            r.WorkMilliseconds < 0 || r.ReapMilliseconds is < 0 or > 3000 ||
            ProcessAccountingOracle.Qualify(a, new(r.HelperProcessId, r.HelperCreationTime), image, hash) != AccountingReason.None)
            return false;
        var t = a.BlockedControl!;
        long measured = (long)(1000 * ((t.First!.Timestamp - t.ArmedAt) / (double)t.Frequency));
        if (r.WorkMilliseconds != measured) return false;
        return fault == ContainmentCase.Cancellation ? r.Outcome == "Cancelled" && !r.DeadlineExpired :
            r.Outcome is "Cancelled" or "DeadlineExceeded" && r.DeadlineExpired;
    }
}
