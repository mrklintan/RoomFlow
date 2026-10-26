using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32.SafeHandles;
using static RoomFlow.AirPlay.Containment.WindowsContainmentNative;

namespace RoomFlow.AirPlay.Containment;

// Run-local bounded atomic records. No worker queue, detached file work or listener.
public static class AccountingFiles
{
    public static JsonSerializerOptions Json { get; } = new()
    { MaxDepth = 8, RespectRequiredConstructorParameters = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) } };
    public static void Write<T>(string directory, string name, T value)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(value, Json);
        if (bytes.Length > ProcessAccountingContract.MaxJsonBytes) throw new InvalidDataException("Accounting record exceeds capacity.");
        string temporary = Path.Combine(directory, name + ".partial");
        using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) file.Write(bytes);
        File.Move(temporary, Path.Combine(directory, name + ".json"), false);
    }
    public static T Read<T>(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length is <= 0 or > ProcessAccountingContract.MaxJsonBytes) throw new InvalidDataException("Invalid accounting capacity.");
        byte[] bytes = new byte[(int)file.Length]; file.ReadExactly(bytes);
        return JsonSerializer.Deserialize<T>(bytes, Json) ?? throw new InvalidDataException("Invalid accounting record.");
    }
}

[SupportedOSPlatform("windows")]
public sealed class ProcessAccountingCollector
{
    private readonly PinnedContainmentPackage _package;
    private readonly SafeFileHandle _job; // Borrowed, private to owner. Never transferred.
    private readonly string _directory;
    private readonly Dictionary<InertProcessIdentity, SafeFileHandle> _handles = [];
    private readonly List<ProcessEvidence> _ledger = [];
    private readonly List<JobSnapshot> _snapshots = [];
    private readonly List<CoverageReceipt> _coverage = [];
    private AccountingReason _failure;
    private long _ackTicks, _releasedAt;
    private OwnerExitReceipt? _exits;
    private ObserverTerminalReceipt? _terminal;
    private FinalJobReceipt? _final;
    private ResourceReleaseReceipt? _release;
    public AccountingBinding Binding { get; }
    public InertProcessIdentity? Root { get; set; }

    public ProcessAccountingCollector(PinnedContainmentPackage package, SafeFileHandle job,
        InertProcessIdentity owner, string directory)
    {
        _package = package; _job = job; _directory = directory;
        var request = AccountingFiles.Read<AccountingRequest>(Path.Combine(Path.GetDirectoryName(directory)!, "accounting-request.json"));
        if (request.RunId == Guid.Empty || request.Source != package.Manifest.SourceCommit || request.ManifestSha256 != package.ManifestSha256 ||
            request.WindowsBuild != Environment.OSVersion.VersionString || request.Case != "Inspection")
            throw new InvalidDataException("Accounting request binding rejected.");
        Binding = new(1, request, owner, Guid.NewGuid());
        AccountingFiles.Write(directory, "accounting-start", Binding);
    }

    public async Task CaptureAndCoverAsync(string phase, CancellationToken token)
    {
        if (_snapshots.Count >= ProcessAccountingContract.MaxSnapshots - 1) throw new InvalidDataException("Snapshot capacity exhausted.");
        var snapshot = Capture(phase, _snapshots.Count, InventoryKind.CompleteJobSnapshot);
        _snapshots.Add(snapshot);
        AccountingFiles.Write(_directory, $"snapshot-{snapshot.Sequence:D2}", snapshot);
        try
        {
            var coverage = await WaitAsync<CoverageReceipt>($"coverage-{snapshot.Sequence:D2}", token).ConfigureAwait(false);
            _coverage.Add(coverage);
            var reason = ProcessAccountingOracle.CoverageFailure(snapshot, coverage);
            if (reason != AccountingReason.None) Fail(reason);
        }
        catch (Exception) { Fail(AccountingReason.AcknowledgementMissing); }
        var failure = ProcessAccountingOracle.SnapshotFailure(snapshot);
        if (failure != AccountingReason.None) Fail(failure);
        foreach (var member in snapshot.Ledger)
        {
            if (Root is null) { Fail(AccountingReason.UnexpectedMember); break; }
            failure = ProcessAccountingOracle.RoleFailure(member, Root, Binding.Owner, _package.ExecutablePath, RootFile().Sha256);
            if (failure != AccountingReason.None) Fail(failure);
        }
        if (_failure != AccountingReason.None) throw new InvalidDataException("Process accounting did not qualify.");
    }

    private ContainmentFile RootFile() => _package.Manifest.Files.Single(file =>
        string.Equals(file.Path, _package.Manifest.Executable, StringComparison.OrdinalIgnoreCase));

    private JobSnapshot Capture(string phase, int sequence, InventoryKind kind)
    {
        long started = Stopwatch.GetTimestamp();
        var before = QueryAccounting(_job); var pids = QueryPidEvidence(_job);
        var members = new List<ProcessEvidence>();
        foreach (int pid in pids.Pids)
        {
            if (_ledger.Count >= ProcessAccountingContract.MaxIdentities && !_ledger.Any(row => row.ObservedPid == pid))
            { Fail(AccountingReason.CapacityExceeded); break; }
            ProcessEvidence row;
            try
            {
                var handle = OpenProcess(QueryAndSynchronize, false, (uint)pid); Valid(handle);
                try
                {
                    var identity = new InertProcessIdentity(checked((int)GetProcessId(handle)), CreationTime(handle));
                    Check(IsProcessInJob(handle, _job, out bool inside));
                    if (!inside || identity.ProcessId != pid || identity.CreationTime <= 0)
                        throw new InvalidDataException("Job member identity rejected.");
                    if (!_handles.ContainsKey(identity)) { _handles.Add(identity, handle); handle = null!; }
                    string? image = null; int error = 0;
                    try { image = ImagePath(_handles[identity]); } catch (System.ComponentModel.Win32Exception e) { error = e.NativeErrorCode; }
                    bool root = identity == Root;
                    bool local = ProcessAccountingContract.IsLocalImagePath(image);
                    bool pinned = root && image == _package.ExecutablePath && local;
                    int? parentPid = ParentPidOf(pid);
                    InertProcessIdentity? parentIdentity = parentPid == Binding.Owner.ProcessId ? Binding.Owner :
                        _handles.Keys.SingleOrDefault(member => member.ProcessId == parentPid);
                    var relation = parentIdentity == Binding.Owner ? RelationshipStatus.BoundToRetainedOwner :
                        parentIdentity is not null ? RelationshipStatus.BoundToRetainedMember :
                        parentPid.HasValue ? RelationshipStatus.Unresolved : RelationshipStatus.Unavailable;
                    var status = image is null ? ImageEvidenceStatus.Unavailable : !local ? ImageEvidenceStatus.RejectedPath :
                        pinned ? ImageEvidenceStatus.PinnedLockedPayload : ImageEvidenceStatus.NotReadUnreviewedImage;
                    row = new(pid, identity, true, image, status, pinned ? RootFile().Sha256 : null,
                        pinned ? RootFile().Bytes : null, parentPid, parentIdentity, relation,
                        root ? ProcessRole.RootHelper : ProcessRole.Unknown, true, Stopwatch.GetTimestamp(),
                        image is null ? AccountingReason.ImageUnavailable : AccountingReason.None, error);
                }
                finally { handle?.Dispose(); }
            }
            catch (Exception e)
            {
                row = new(pid, null, false, null, ImageEvidenceStatus.Unavailable, null, null, null, null,
                    RelationshipStatus.Unavailable, ProcessRole.Unknown, false, Stopwatch.GetTimestamp(), AccountingReason.QueryFailed,
                    e is System.ComponentModel.Win32Exception native ? native.NativeErrorCode : 0);
            }
            int priorIndex = _ledger.FindIndex(prior => row.Identity is not null ? prior.Identity == row.Identity :
                prior.Identity is null && prior.ObservedPid == pid);
            if (priorIndex >= 0) _ledger[priorIndex] = row;
            else if (_ledger.Count < ProcessAccountingContract.MaxIdentities) _ledger.Add(row);
            else Fail(AccountingReason.CapacityExceeded);
            members.Add(row);
        }
        var after = QueryAccounting(_job);
        var snapshot = new JobSnapshot(Binding, sequence, phase, kind, started, Stopwatch.GetTimestamp(), Stopwatch.Frequency,
            before, pids, after, members.ToArray(), _ledger.ToArray(), AccountingStatus.Complete, AccountingReason.None);
        var reason = ProcessAccountingOracle.SnapshotFailure(snapshot);
        return reason == AccountingReason.None ? snapshot : snapshot with { Status = AccountingStatus.Incomplete, Reason = reason };
    }

    public static ProcessExitEvidence ObserveExit(InertProcessIdentity identity, SafeFileHandle handle, string? image)
    {
        uint wait = WaitForSingleObject(handle, 0); long tick = Stopwatch.GetTimestamp();
        if (wait != 0) return new(identity, image, wait == 258 ? ProcessWaitState.Alive : ProcessWaitState.Failed, tick,
            false, null, null, AccountingReason.ExitEvidenceMissing, 0);
        bool ok = GetExitCodeProcess(handle, out uint code);
        long? exited = null; int error = ok ? 0 : System.Runtime.InteropServices.Marshal.GetLastWin32Error();
        try { exited = ExitTime(handle); } catch (System.ComponentModel.Win32Exception e) { error = e.NativeErrorCode; }
        return new(identity, image, ProcessWaitState.Exited, tick, ok, ok ? unchecked((int)code) : null, exited,
            ok && exited is > 0 ? AccountingReason.None : AccountingReason.ExitEvidenceMissing, error);
    }

    public async Task CompleteCleanupAsync(bool ipcDrained, Action closeOriginalProcessReferences, CancellationToken token)
    {
        var rows = _handles.Select(pair => ObserveExit(pair.Key, pair.Value,
            _ledger.FirstOrDefault(row => row.Identity == pair.Key)?.ImagePath)).ToArray();
        _exits = new(Binding, _ledger.ToArray(), rows, ipcDrained, Stopwatch.GetTimestamp());
        AccountingFiles.Write(_directory, "owner-exits", _exits);
        foreach (var handle in _handles.Values) handle.Dispose(); _handles.Clear();
        closeOriginalProcessReferences(); // Includes original primary thread AND process handles.
        _releasedAt = Stopwatch.GetTimestamp();
        try
        {
            _terminal = await WaitAsync<ObserverTerminalReceipt>("observer-terminal", token).ConfigureAwait(false);
            if (_terminal.Binding != Binding || !_terminal.AllProcessReferencesReleased) Fail(AccountingReason.ReferencesNotReleased);
        }
        catch (Exception) { Fail(AccountingReason.AcknowledgementMissing); }
        var final = Capture("final-empty", _snapshots.Count, InventoryKind.FinalEmptyJob);
        bool empty = final.Status == AccountingStatus.Complete && final.Pids.Listed == 0 && final.Pids.Assigned == 0 &&
            final.After.ActiveProcesses == 0;
        if (!empty) Fail(AccountingReason.FinalJobNotProvenEmpty);
        _final = new(Binding, final, true, _terminal?.AllProcessReferencesReleased == true,
            _releasedAt, _terminal?.ReleasedAt ?? 0, empty ? AccountingReason.None : AccountingReason.FinalJobNotProvenEmpty);
        AccountingFiles.Write(_directory, "final-job", _final);
    }

    public void Released(bool ipcDrained)
    {
        _release = new(Binding, ipcDrained, _releasedAt > 0, true, true, Stopwatch.GetTimestamp());
        AccountingFiles.Write(_directory, "resource-release", _release);
    }
    public ProcessAccountingResult Result()
    {
        var result = new ProcessAccountingResult(Binding, _snapshots.ToArray(), _coverage.ToArray(), _exits, _terminal, _final, _release,
            _failure == AccountingReason.None ? AccountingStatus.Complete : _failure == AccountingReason.UnexpectedMember ? AccountingStatus.Fail : AccountingStatus.Incomplete, _failure);
        var reason = _failure != AccountingReason.None ? _failure : Root is not null ?
            ProcessAccountingOracle.Qualify(result, Root, _package.ExecutablePath, RootFile().Sha256) : AccountingReason.MissingRecord;
        return result with { Status = reason == AccountingReason.None ? AccountingStatus.Complete : reason == AccountingReason.UnexpectedMember ? AccountingStatus.Fail : AccountingStatus.Incomplete, Reason = reason };
    }
    private void Fail(AccountingReason reason) { if (_failure == AccountingReason.None) _failure = reason; }
    private async Task<T> WaitAsync<T>(string name, CancellationToken token)
    {
        long start = Stopwatch.GetTimestamp();
        try
        {
            string path = Path.Combine(_directory, name + ".json");
            while (!File.Exists(path))
            {
                token.ThrowIfCancellationRequested();
                if (Stopwatch.GetElapsedTime(start).TotalSeconds >= 1 ||
                    (_ackTicks + Stopwatch.GetTimestamp() - start) / (double)Stopwatch.Frequency >= 2)
                    throw new TimeoutException("Accounting acknowledgement budget expired.");
                await Task.Delay(2, token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            T value = AccountingFiles.Read<T>(path);
            if (Stopwatch.GetElapsedTime(start).TotalSeconds > 1 ||
                (_ackTicks + Stopwatch.GetTimestamp() - start) / (double)Stopwatch.Frequency > 2)
                throw new TimeoutException("Accounting acknowledgement exceeded its budget.");
            return value;
        }
        finally { _ackTicks += Stopwatch.GetTimestamp() - start; }
    }
}
