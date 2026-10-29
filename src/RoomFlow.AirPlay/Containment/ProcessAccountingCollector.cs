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
    private AccountingRejection? _workRejection;
    public AccountingRejection? WorkAccountingRejection => Volatile.Read(ref _workRejection);
    private AccountingPhase _phase, _failurePhase;
    private int _failureNativeError;
    private InertLaunchReceipt? _launch;
    private InertDescendantReceipt? _descendant;
    public JobSnapshot? LatestSnapshot => _snapshots.LastOrDefault();
    private BlockedControlTrace? _blockedControl;
    private RootProtocolTrace? _protocolControl;
    private InitializationTrace? _initialization;
    public void RecordInitializationStart(InitializationStart start) => WriteWork("initialization-start", start, AccountingPhase.Initialization);
    public void RecordInitialization(InitializationTrace trace)
    {
        _initialization = trace;
        if (trace.Fault is not null) WriteFinal("initialization-fault", trace.Fault);
        WriteFinal("initialization-transition", trace);
    }
    public void RecordProtocolControl(RootProtocolTrace trace)
    {
        _protocolControl = trace;
        if (trace.Entry is { Site: RootFaultSite.OwnerPipePeer }) WriteFinal("protocol-fault-entry", trace.Entry);
        if (trace.Observation is not null) WriteFinal("protocol-fault-observation", trace.Observation);
        WriteFinal("protocol-transition", trace);
    }
    public void RecordBlockedControl(BlockedControlTrace trace)
    {
        _blockedControl = trace;
        WriteFinal("termination-transition", trace);
    }
    public AccountingRejection? FinalAccountingRejection { get; private set; }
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
        AccountingRequest request;
        try { request = AccountingFiles.Read<AccountingRequest>(Path.Combine(Path.GetDirectoryName(directory)!, "accounting-request.json")); }
        catch (Exception) { throw new ProcessAccountingRejectedException(new(AccountingReason.MissingRecord, AccountingStatus.Incomplete, AccountingPhase.Initialization)); }
        if (request.RunId == Guid.Empty || request.Source != package.Manifest.SourceCommit || request.ManifestSha256 != package.ManifestSha256 ||
            request.WindowsBuild != Environment.OSVersion.VersionString || !ContainmentCasePolicy.ValidRequest(request))
            throw new ProcessAccountingRejectedException(new(AccountingReason.WrongRun, AccountingStatus.Incomplete, AccountingPhase.Initialization));
        Binding = new(ProcessAccountingContract.Schema, request, owner, Guid.NewGuid());
        WriteWork("accounting-start", Binding, AccountingPhase.Initialization);
    }

    public async Task CaptureAndCoverAsync(string phase, CancellationToken token)
    {
        _phase = Phase(phase);
        if (_snapshots.Count >= ProcessAccountingContract.MaxSnapshots - 1)
            throw new ProcessAccountingRejectedException(new(AccountingReason.CapacityExceeded, AccountingStatus.Incomplete, _phase));
        var snapshot = Capture(phase, _snapshots.Count, InventoryKind.CompleteJobSnapshot);
        _snapshots.Add(snapshot);
        var failure = ProcessAccountingClassification.Snapshot(snapshot, _phase);
        if (failure is not null) Fail(failure);
        if (Enum.TryParse<ContainmentCase>(Binding.Request.Case, out var value) && ContainmentCasePolicy.IsInitialization(value) &&
            (snapshot.Before.TotalProcesses != 0 || snapshot.After.TotalProcesses != 0 || snapshot.Members.Length != 0 || snapshot.Ledger.Length != 0))
            Fail(AccountingReason.LifetimeAccountingGap);
        WriteWork($"snapshot-{snapshot.Sequence:D2}", snapshot, _phase);
        CoverageReceipt? coverage = null;
        try
        {
            coverage = await WaitAsync<CoverageReceipt>($"coverage-{snapshot.Sequence:D2}", token).ConfigureAwait(false);
            _coverage.Add(coverage);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (_failure == AccountingReason.None) throw;
            // A raw owner failure already observed before cancellation remains the primary cause.
        }
        catch (Exception) { } // Missing/unreadable acknowledgement is classified below, after owner facts.
        failure = ProcessAccountingClassification.Work(snapshot, coverage, Root, _package.ExecutablePath, RootFile().Sha256, _phase, _descendant);
        if (failure is not null) Fail(failure);
        if (_failure != AccountingReason.None) throw Rejection();
    }

    public void RecordLaunch(InertLaunchReceipt receipt)
    {
        if (Root is null || !InertLaunchContract.Valid(receipt, Binding, Root, _package.ExecutablePath, RootFile().Sha256, receipt.BeforeResumeAt))
            throw new ProcessAccountingRejectedException(new(AccountingReason.WrongRun, AccountingStatus.Incomplete, AccountingPhase.BeforeResume));
        WriteWork("launch", receipt, AccountingPhase.BeforeResume);
        _launch = receipt;
    }

    private ContainmentFile RootFile() => _package.Manifest.Files.Single(file =>
        string.Equals(file.Path, _package.Manifest.Executable, StringComparison.OrdinalIgnoreCase));

    public void ReadDescendant()
    {
        var receipt = AccountingFiles.Read<InertDescendantReceipt>(Path.Combine(_directory, "descendant.json"));
        if (Root is null || !RetainedTreeContract.Valid(receipt, Binding, Root, _package.ExecutablePath, RootFile().Sha256, Stopwatch.GetTimestamp()))
            throw new ProcessAccountingRejectedException(new(AccountingReason.WrongRun, AccountingStatus.Incomplete, AccountingPhase.PostInspect));
        _descendant = receipt;
    }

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
                    bool leaf = identity == _descendant?.Leaf;
                    bool pinned = (root || leaf) && image == _package.ExecutablePath && local;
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
                        root ? ProcessRole.RootHelper : leaf ? ProcessRole.InertDescendant : ProcessRole.Unknown, true, Stopwatch.GetTimestamp(),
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
        return ProcessAccountingClassification.Record(snapshot, _phase);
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
        _phase = AccountingPhase.Final;
        var rows = _handles.Select(pair => ObserveExit(pair.Key, pair.Value,
            _ledger.FirstOrDefault(row => row.Identity == pair.Key)?.ImagePath)).ToArray();
        _exits = new(Binding, _ledger.ToArray(), rows, ipcDrained, Stopwatch.GetTimestamp());
        if (rows.Length != _ledger.Count || rows.Any(row => row.Reason != AccountingReason.None))
            FinalFail(AccountingReason.ExitEvidenceMissing, nativeError: rows.Select(row => row.NativeError).FirstOrDefault(code => code != 0));
        WriteFinal("owner-exits", _exits);
        try
        {
            foreach (var handle in _handles.Values) handle.Dispose(); _handles.Clear();
            closeOriginalProcessReferences(); // Original primary thread AND process handles, before owner waits for observer.
            _releasedAt = Stopwatch.GetTimestamp();
        }
        catch (Exception)
        {
            FinalFail(AccountingReason.ReferencesNotReleased);
            throw new ProcessAccountingRejectedException(FinalAccountingRejection!);
        }
        try
        {
            _terminal = await WaitAsync<ObserverTerminalReceipt>("observer-terminal", token).ConfigureAwait(false);
            if (_terminal.Binding != Binding || !_terminal.AllProcessReferencesReleased) FinalFail(AccountingReason.ReferencesNotReleased);
            if (_terminal.OmissionCount != 0 || _terminal.Exits.Length != rows.Length ||
                _terminal.Exits.Any(row => row.Wait != ProcessWaitState.Exited || !row.ExitQuerySucceeded || row.Reason != AccountingReason.None) ||
                !rows.Select(row => row.Identity).OrderBy(row => row.ProcessId).SequenceEqual(_terminal.Exits.Select(row => row.Identity).OrderBy(row => row.ProcessId)))
                FinalFail(AccountingReason.ExitEvidenceMissing);
        }
        catch (Exception) { FinalFail(AccountingReason.AcknowledgementMissing); }
        var final = Capture("final-empty", _snapshots.Count, InventoryKind.FinalEmptyJob);
        var failure = ProcessAccountingClassification.Snapshot(final, AccountingPhase.Final);
        bool empty = failure is null && final.Status == AccountingStatus.Complete && final.Pids.Listed == 0 && final.Pids.Assigned == 0 && final.After.ActiveProcesses == 0;
        if (failure is not null) FinalAccountingRejection ??= failure;
        else if (!empty) FinalFail(AccountingReason.FinalJobNotProvenEmpty);
        _final = new(Binding, final, true, _terminal?.AllProcessReferencesReleased == true,
            _releasedAt, _terminal?.ReleasedAt ?? 0, failure?.Reason ?? (empty ? AccountingReason.None : AccountingReason.FinalJobNotProvenEmpty));
        WriteFinal("final-job", _final);
    }

    public void Released(bool ipcDrained)
    {
        _release = new(Binding, ipcDrained, _releasedAt > 0, true, true, Stopwatch.GetTimestamp());
        if (!WriteFinal("resource-release", _release, AccountingPhase.ResourceRelease)) _release = null;
        if (ContainmentCasePolicy.IsInitialization(Enum.Parse<ContainmentCase>(Binding.Request.Case)))
        {
            var assessment = InitializationOracle.Assess(RawResult(AccountingReason.None));
            if (assessment.WorkFailure is { } work) Fail(work); // Preserve the already latched first work cause.
            FinalAccountingRejection ??= assessment.CleanupFailure;
            // CaseFailure is deliberately not an accounting or final-cleanup rejection.
        }
        // Only the otherwise complete positive path receives a final qualification failure here.
        // A prior protocol/accounting stop is not relabelled merely for its intentionally short prefix.
        if (!ContainmentCasePolicy.IsInitialization(Enum.Parse<ContainmentCase>(Binding.Request.Case)) &&
            _failure == AccountingReason.None && FinalAccountingRejection is null && _snapshots.Count == ContainmentCasePolicy.Phases(Binding.Request.Case).Length && Root is not null)
        {
            var reason = ProcessAccountingOracle.Qualify(RawResult(AccountingReason.None), Root, _package.ExecutablePath, RootFile().Sha256);
            if (reason != AccountingReason.None) FinalFail(reason);
        }
    }
    private ProcessAccountingResult RawResult(AccountingReason reason) => new(Binding, _snapshots.ToArray(), _coverage.ToArray(),
        _exits, _terminal, _final, _release, _launch, reason == AccountingReason.None ? AccountingStatus.Complete : Status(reason), reason, _blockedControl, _protocolControl, _initialization, _descendant);
    public ProcessAccountingResult Result()
    {
        var reason = _failure != AccountingReason.None ? _failure : FinalAccountingRejection?.Reason ?? AccountingReason.None;
        var result = RawResult(reason);
        if (ContainmentCasePolicy.IsInitialization(Enum.Parse<ContainmentCase>(Binding.Request.Case))) return result;
        if (reason == AccountingReason.None) reason = Root is not null ?
            ProcessAccountingOracle.Qualify(result, Root, _package.ExecutablePath, RootFile().Sha256) : AccountingReason.MissingRecord;
        return result with { Status = reason == AccountingReason.None ? AccountingStatus.Complete : Status(reason), Reason = reason };
    }
    private static AccountingStatus Status(AccountingReason reason) => reason is AccountingReason.UnexpectedMember or AccountingReason.UnknownRole ? AccountingStatus.Fail : AccountingStatus.Incomplete;
    private static AccountingPhase Phase(string value) => value switch
    {
        "baseline" => AccountingPhase.Baseline, "after-creation" => AccountingPhase.AfterCreation,
        "before-resume" => AccountingPhase.BeforeResume, "pre-inspect" => AccountingPhase.PreInspect,
        "post-rejection" => AccountingPhase.PostRejection, "post-inspect" => AccountingPhase.PostInspect, "pre-stop" => AccountingPhase.PreStop, _ => AccountingPhase.Final
    };
    private void Fail(AccountingReason reason, int nativeError = 0)
    {
        if (_phase == AccountingPhase.Final) { FinalFail(reason, nativeError: nativeError); return; }
        Fail(new(reason, Status(reason), _phase, nativeError));
    }
    private void Fail(AccountingRejection rejection)
    {
        // Publish the whole first cause before any asynchronous coverage wait can be cancelled.
        if (Interlocked.CompareExchange(ref _workRejection, rejection, null) is null)
        { _failure = rejection.Reason; _failurePhase = rejection.Phase; _failureNativeError = rejection.NativeError; }
    }
    private ProcessAccountingRejectedException Rejection() => new(WorkAccountingRejection ?? new(_failure, Status(_failure), _failurePhase, _failureNativeError));
    private void FinalFail(AccountingReason reason, AccountingPhase phase = AccountingPhase.Final, int nativeError = 0)
    { FinalAccountingRejection ??= new(reason, Status(reason), phase, nativeError); }
    private void WriteWork<T>(string name, T value, AccountingPhase phase)
    {
        try { AccountingFiles.Write(_directory, name, value); }
        catch (Exception)
        {
            if (_failure != AccountingReason.None) throw Rejection();
            throw new ProcessAccountingRejectedException(new(AccountingReason.MissingRecord, AccountingStatus.Incomplete, phase));
        }
    }
    private bool WriteFinal<T>(string name, T value, AccountingPhase phase = AccountingPhase.Final)
    {
        try { AccountingFiles.Write(_directory, name, value); return true; }
        catch (Exception) { FinalFail(AccountingReason.MissingRecord, phase); return false; }
    }
    private async Task<T> WaitAsync<T>(string name, CancellationToken token)
    {
        long start = Stopwatch.GetTimestamp();
        double seconds = name == "observer-terminal" ? .5 : 1;
        try
        {
            string path = Path.Combine(_directory, name + ".json");
            while (!File.Exists(path))
            {
                token.ThrowIfCancellationRequested();
                if (Stopwatch.GetElapsedTime(start).TotalSeconds >= seconds ||
                    (_ackTicks + Stopwatch.GetTimestamp() - start) / (double)Stopwatch.Frequency >= 2)
                    throw new TimeoutException("Accounting acknowledgement budget expired.");
                await Task.Delay(2, token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            T value = AccountingFiles.Read<T>(path);
            if (Stopwatch.GetElapsedTime(start).TotalSeconds > seconds ||
                (_ackTicks + Stopwatch.GetTimestamp() - start) / (double)Stopwatch.Frequency > 2)
                throw new TimeoutException("Accounting acknowledgement exceeded its budget.");
            return value;
        }
        finally { _ackTicks += Stopwatch.GetTimestamp() - start; }
    }
}
