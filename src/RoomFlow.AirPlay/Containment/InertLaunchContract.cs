namespace RoomFlow.AirPlay.Containment;

// Immutable owner configuration. It is not a measurement of all child handles or kernel instructions.
public sealed record InertLaunchArguments(string Profile, uint CreationFlags, uint StartupFlags, ushort ShowWindow,
    long StandardInput, long StandardOutput, long StandardError, InertProcessIdentity Parent,
    int InheritedHandleCount, bool ParentOnly, bool CreationTimeJobList);
// Native values never enter receipt/JSON and never transfer ownership. Owner keeps the real SafeHandles alive.
internal sealed record InertLaunchDescriptor(InertLaunchArguments Arguments, nint JobHandle, nint ParentHandle);
public sealed record InertLaunchReceipt(AccountingBinding Binding, InertProcessIdentity Root, string ImagePath,
    string Sha256, int Subsystem, InertLaunchArguments Arguments, bool ApiSucceeded, int NativeError,
    long StartedAt, long ReturnedAt, long RetainedAt, long BeforeResumeAt);

public static class InertLaunchContract
{
    public const string Profile = "DetachedConsoleHelper.v1";
    public const uint CreationFlags = 0x0008040c;
    public const int Subsystem = 3;
    public static InertLaunchArguments Arguments(InertProcessIdentity parent) => new(Profile, CreationFlags, 1, 0, 0, 0, 0, parent, 1, true, true);
    public static bool Valid(InertLaunchArguments? value, InertProcessIdentity parent) =>
        value is not null && value.Profile == Profile && value.CreationFlags == CreationFlags && value.StartupFlags == 1 && value.ShowWindow == 0 &&
        value.StandardInput == 0 && value.StandardOutput == 0 && value.StandardError == 0 && value.Parent == parent &&
        parent.ProcessId > 0 && parent.CreationTime > 0 && value.InheritedHandleCount == 1 && value.ParentOnly && value.CreationTimeJobList;
    public static bool Valid(InertLaunchReceipt? receipt, AccountingBinding binding, InertProcessIdentity root,
        string image, string hash, long beforeResumeSnapshotAt) => receipt is not null && receipt.Binding == binding &&
        receipt.Root == root && root.ProcessId > 0 && root.CreationTime > binding.Owner.CreationTime &&
        receipt.ImagePath == image && receipt.Sha256 == hash && receipt.Subsystem == Subsystem &&
        Valid(receipt.Arguments, binding.Owner) && receipt.ApiSucceeded && receipt.NativeError == 0 &&
        receipt.StartedAt > 0 && receipt.ReturnedAt >= receipt.StartedAt && receipt.RetainedAt >= receipt.ReturnedAt &&
        receipt.BeforeResumeAt >= receipt.RetainedAt && receipt.BeforeResumeAt <= beforeResumeSnapshotAt;

    // The owner retains the original identity before collecting any root inventory. Receipt
    // publication (BeforeResumeAt) follows the acknowledged after-creation snapshot instead.
    public static bool ValidHistory(InertLaunchReceipt? receipt, JobSnapshot[] snapshots, CoverageReceipt[] coverage)
    {
        if (receipt is null || snapshots.Length == 0 || snapshots.Length != coverage.Length) return false;
        bool observed = false;
        for (int index = 0; index < snapshots.Length; index++)
        {
            var snapshot = snapshots[index]; var covered = coverage[index];
            var rows = snapshot.Members.Concat(snapshot.Ledger).Where(row => row.Identity == receipt.Root).ToArray();
            if (rows.Length > 0)
            {
                observed = true;
                if (snapshot.StartedAt < receipt.RetainedAt || rows.Any(row => row.Timestamp < receipt.RetainedAt)) return false;
            }
            if (covered.Retained.Contains(receipt.Root) && covered.Timestamp < receipt.RetainedAt) return false;
            if (covered.Rows.Any(row => (row.ObservedIdentity == receipt.Root || row.Target.Identity == receipt.Root) &&
                (row.Timestamp < receipt.RetainedAt || row.Target.Timestamp < receipt.RetainedAt))) return false;
        }
        return observed;
    }
}

public enum AccountingPhase { None, Initialization, Baseline, AfterCreation, BeforeResume, PreInspect, PostInspect, PreStop, Final, ResourceRelease, PostRejection }
public sealed record AccountingRejection(AccountingReason Reason, AccountingStatus Status, AccountingPhase Phase, int NativeError = 0);
public sealed class ProcessAccountingRejectedException : IOException
{
    public AccountingRejection Rejection { get; }
    public ProcessAccountingRejectedException(AccountingRejection rejection) : base(rejection.Reason.ToString())
    {
        if (!Enum.IsDefined(rejection.Reason) || !Enum.IsDefined(rejection.Status) || !Enum.IsDefined(rejection.Phase) ||
            rejection.Reason == AccountingReason.None || rejection.Status == AccountingStatus.Complete || rejection.Phase == AccountingPhase.None)
            throw new ArgumentException("Accounting rejection must carry a finite non-success cause.");
        Rejection = rejection;
    }
}
// Read-only diagnostic seam, also implemented by in-memory regression leases. Never performs IO.
public interface IProcessAccountingRejectionSource
{
    // Immutable first captured work cause, readable before coverage/exception delivery completes.
    AccountingRejection? WorkAccountingRejection => null;
    AccountingRejection? FinalAccountingRejection { get; }
}
