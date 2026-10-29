using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;
using RoomFlow.AirPlay.Helper;
using static RoomFlow.AirPlay.Containment.WindowsContainmentNative;

namespace RoomFlow.AirPlay.Containment;

[SupportedOSPlatform("windows")]
public sealed class WindowsContainedHelperLease : IContainedHelperLease, IProcessAccountingRejectionSource, IIndependentContainmentBudget
{
    private readonly PinnedContainmentPackage _package;
    private readonly ContainmentCase _case;
    private readonly Action<ContainmentCheckpoint> _phase;
    private readonly long _ownerStartedAt;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ManualResetEventSlim _terminate = new(), _shutdown = new();
    private SafeFileHandle? _job, _process, _thread, _parent;
    private NamedPipeServerStream? _pipe;
    private Thread? _watchdog;
    private Timer? _cancelInjection;
    private CancellationTokenRegistration _caller;
    private Task? _io;
    private int _busy, _released;
    private bool _connected;
    private bool _treeReaped;
    private bool _membershipVerified, _inheritanceVerified;
    private TerminationLatch? _terminationLatch;
    private ProcessAccountingCollector? _accounting;
    public AccountingRejection? WorkAccountingRejection => _accounting?.WorkAccountingRejection;
    public AccountingRejection? FinalAccountingRejection => _accounting?.FinalAccountingRejection;
    public ProcessAccountingResult? Accounting => _accounting?.Result();
    public HelperMilestone Milestones { get; private set; }
    public int? ActualExitCode { get; private set; }
    public long ProcessCreationTime { get; private set; }
    public LaunchFault LaunchFault { get; private set; }
    private InertProcessIdentity? _ownerIdentity;
    private long _armedAt, _terminationAt, _reapedAt;
    private BlockedStopState? _stopState;
    private string? _evidenceDirectory;
    private RootFaultEntry? _protocolEntry;
    private RootFaultObservation? _protocolObservation;
    private long _helloWriteStartedAt, _helloWrittenAt;
    private InitializationStart? _initializationStart;
    public InitializationFault? InitializationFault { get; private set; }
    private bool _unexpectedReturned;
    private int _returnedTerminationAttempted, _returnedTerminationError, _returnedTerminationCompleted;
    private bool? _returnedTerminationSucceeded;
    private InertProcessIdentity? _unexpectedIdentity;
    private bool? _unexpectedMembership;
    public TimeSpan RemainingReapBudget => _stopState?.First is not { } first ? TimeSpan.FromSeconds(3) :
        TimeSpan.FromSeconds(3) - Stopwatch.GetElapsedTime(first.Timestamp);
    public bool ExpectedBlockedStop => _case == ContainmentCase.Cancellation
        ? _stopState?.First?.Trigger == StopTrigger.CancellationInjection
        : _case == ContainmentCase.Deadline && _stopState?.First?.Trigger == StopTrigger.WorkDeadline;
    public int ProcessId { get; private set; }
    public bool DeadlineExpired { get; private set; }
    public int KillError { get; private set; }
    public string Stage { get; private set; } = "JobSetup";
    public bool ReapFaultEnabled { get; set; }
    public CancellationToken Lifetime => _lifetime.Token;
    public bool NoParallelRejected { get; internal set; }
    public long WorkMilliseconds => _armedAt == 0 || _terminationAt == 0 ? 0 : (long)Stopwatch.GetElapsedTime(_armedAt, _terminationAt).TotalMilliseconds;
    public long ReapMilliseconds => _terminationAt == 0 || _reapedAt == 0 ? 0 : (long)Stopwatch.GetElapsedTime(_terminationAt, _reapedAt).TotalMilliseconds;

    // Allocation alone has no native side effect. Host reserves before Initialize.
    public WindowsContainedHelperLease(PinnedContainmentPackage package, ContainmentCase fault,
        Action<ContainmentCheckpoint> phase, long ownerStartedAt = 0)
    { _package = package; _case = fault; _phase = phase; _ownerStartedAt = ownerStartedAt; }

    public void Initialize(string evidenceDirectory, CancellationToken caller)
    {
        if (!ContainmentCasePolicy.Allowed(_case)) throw new ArgumentException("Case remains held.");
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) || IntPtr.Size != 8)
            throw new PlatformNotSupportedException("The containment package requires Windows 11 x64.");
        if (_package.Manifest.WindowsBuild != Environment.OSVersion.VersionString)
            throw new PlatformNotSupportedException("The Windows build does not match this reviewed package.");
        _job = CreateJobObjectW(0, null); Valid(_job);
        var limits = new ExtendedLimits { Basic = new BasicLimits { Flags = JobFlags, ActiveProcesses = 2 }, JobMemory = 512u * 1024 * 1024 };
        Check(SetInformationJobObject(_job, 9, ref limits, (uint)Marshal.SizeOf<ExtendedLimits>()));
        _terminationLatch = new TerminationLatch(Path.Combine(evidenceDirectory, "termination-latch.bin"), true);
        _armedAt = Stopwatch.GetTimestamp();
        _stopState = new(_armedAt, Stopwatch.Frequency);
        _evidenceDirectory = evidenceDirectory;
        _caller = caller.Register(() => Stop(StopTrigger.CallerCancellation));
        _watchdog = new Thread(Watch) { IsBackground = true, Name = "RoomFlow inert helper deadline" };
        _watchdog.Start(); // Independent of pipe/native worker and armed BEFORE process creation.
        string pipeName = "RoomFlow-P03-" + Guid.NewGuid().ToString("N");
        Stage = "PipeAcl";
        using var identity = WindowsIdentity.GetCurrent();
        string sid = identity.User?.Value ?? throw new InvalidDataException("Missing current-user identity.");
        if (_case == ContainmentCase.AclMismatch) sid = "S-1-5-18";
        Check(ConvertStringSecurityDescriptorToSecurityDescriptorW($"D:P(A;;GA;;;{sid})", 1, out nint sd, out _));
        try
        {
            var security = new SecurityAttributes { Length = (uint)Marshal.SizeOf<SecurityAttributes>(), Descriptor = sd, Inherit = false };
            var pipeHandle = CreateNamedPipeW(@"\\.\pipe\" + pipeName, 3 | 0x40000000 | 0x00080000, 8, 1, 8192, 8192, 0, ref security);
            try { Valid(pipeHandle); _pipe = new NamedPipeServerStream(PipeDirection.InOut, true, false, pipeHandle); }
            catch { pipeHandle.Dispose(); throw; }
        }
        finally { LocalFree(sd); }
        Stage = "Attributes";
        _parent = OpenProcess(QueryAndSynchronize, true, (uint)Environment.ProcessId); Valid(_parent);
        _ownerIdentity = new(Environment.ProcessId, CreationTime(_parent));
        if (ContainmentCasePolicy.Allowed(_case))
        {
            _accounting = new(_package, _job, _ownerIdentity, evidenceDirectory);
            if (_accounting.Binding.Request.Case != _case.ToString())
                throw new ProcessAccountingRejectedException(new(AccountingReason.WrongRun, AccountingStatus.Incomplete, AccountingPhase.Initialization));
            _accounting.CaptureAndCoverAsync("baseline", Lifetime).GetAwaiter().GetResult();
        }
        if (ContainmentCasePolicy.IsInitialization(_case))
        {
            _initializationStart = new(_accounting!.Binding, _armedAt, _stopState!.WorkDueAt);
            _accounting.RecordInitializationStart(_initializationStart);
        }
        LaunchFault = _case switch
        {
            ContainmentCase.AttributeFailure => LaunchFault.UnknownAttribute,
            ContainmentCase.InheritanceFailure => LaunchFault.InvalidInheritedHandle,
            ContainmentCase.CreateFailure => LaunchFault.MissingWorkingDirectory,
            ContainmentCase.ContainmentFailure => LaunchFault.InvalidJobHandle,
            ContainmentCase.NestingFailure => LaunchFault.RestrictedHostNesting,
            _ => LaunchFault.None
        };
        var launch = new InertLaunchDescriptor(InertLaunchContract.Arguments(_ownerIdentity), _job.DangerousGetHandle(), _parent.DangerousGetHandle());
        if (!InertLaunchContract.Valid(launch.Arguments, _ownerIdentity)) throw new InvalidDataException("Launch profile rejected.");
        using var attributes = new CreationAttributes(_job, _parent, _case, launch, RecordInitializationFault);
        _inheritanceVerified = true; // Constructor checked actual Job/parent handle flags and exact list.
        string tmp = Path.Combine(evidenceDirectory, "tmp"); Directory.CreateDirectory(tmp);
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string environment = string.Join('\0', new[] { "COMPlus_EnableDiagnostics=0", "DOTNET_EnableDiagnostics=0",
            "DOTNET_CLI_TELEMETRY_OPTOUT=1", "SystemRoot=" + windows, "TEMP=" + tmp, "TMP=" + tmp, "windir=" + windows }) + "\0\0";
        nint block = Marshal.StringToHGlobalUni(environment);
        try
        {
            var args = new[] { _package.ExecutablePath, "--helper", pipeName,
                _parent.DangerousGetHandle().ToInt64().ToString("X", CultureInfo.InvariantCulture),
                Environment.ProcessId.ToString(CultureInfo.InvariantCulture), _case.ToString(),
                _package.ExecutablePath, evidenceDirectory };
            var command = new StringBuilder(string.Join(' ', args.Select(ContainmentArguments.Quote)));
            var startup = new StartupInfoEx
            { Startup = new StartupInfo { Size = (uint)Marshal.SizeOf<StartupInfoEx>(), Flags = launch.Arguments.StartupFlags,
                ShowWindow = launch.Arguments.ShowWindow, StdIn = (nint)launch.Arguments.StandardInput,
                StdOut = (nint)launch.Arguments.StandardOutput, StdError = (nint)launch.Arguments.StandardError }, Attributes = attributes.Pointer };
            caller.ThrowIfCancellationRequested(); Lifetime.ThrowIfCancellationRequested();
            Emit("creation-call-enter", []);
            Stage = "CreateProcess";
            string cwd = _case == ContainmentCase.CreateFailure ? Path.Combine(_package.DirectoryPath, "__must_not_exist__") : _package.DirectoryPath;
            if (_case == ContainmentCase.CreateFailure && Directory.Exists(cwd)) throw new HelperRejectionException(HelperRejectionReason.ExpectedFaultNotInstalled);
            long creationStartedAt = Stopwatch.GetTimestamp();
            bool created = CreateProcessW(_package.ExecutablePath, command, 0, 0, true,
                launch.Arguments.CreationFlags, block, cwd, ref startup, out var info);
            int creationError = created ? 0 : Marshal.GetLastWin32Error(); // Capture before any intervening operation.
            long creationReturnedAt = Stopwatch.GetTimestamp();
            if (ContainmentCasePolicy.IsInitialization(_case))
                RecordInitializationFault(InitializationSite.CreateProcess, creationError, created, creationStartedAt, creationReturnedAt);
            if (!created)
            {
                var reason = _case switch
                {
                    ContainmentCase.CreateFailure => HelperRejectionReason.MissingWorkingDirectoryRejected,
                    ContainmentCase.ContainmentFailure => HelperRejectionReason.JobListRejected,
                    ContainmentCase.NestingFailure => HelperRejectionReason.RestrictedNestingRejected,
                    _ => HelperRejectionReason.NativeInitializationFailed
                };
                throw new HelperRejectionException(reason, creationError);
            } // No CreateProcess or create-then-assign fallback.
            _process = new SafeFileHandle(info.Process, true); _thread = new SafeFileHandle(info.Thread, true);
            if (ContainmentCasePolicy.IsInitialization(_case))
            {
                // TRUE authenticates handle origin, never Job membership. Publish before metadata queries.
                _unexpectedReturned = InitializationOracle.RequiresOwnedReturnedCleanup(InitializationFault);
                ProcessId = checked((int)info.ProcessId);
                if (_stopState?.First is not null) KillUnexpectedReturned();
                try
                {
                    ProcessCreationTime = CreationTime(_process);
                    if (GetProcessId(_process) != info.ProcessId || ProcessCreationTime <= 0 || ImagePath(_process) != _package.ExecutablePath)
                        throw new ProcessAccountingRejectedException(new(AccountingReason.IdentityMismatch, AccountingStatus.Incomplete, AccountingPhase.Initialization));
                    _unexpectedIdentity = new(ProcessId, ProcessCreationTime);
                    Check(IsProcessInJob(_process, _job, out bool membership)); _unexpectedMembership = membership;
                    if (_unexpectedIdentity is not null) _accounting!.Root = _unexpectedIdentity;
                }
                finally
                {
                    Stop(StopTrigger.ExplicitStop);
                    KillUnexpectedReturned(); // Also covers an earlier watchdog win before handle publication.
                }
                throw new HelperRejectionException(HelperRejectionReason.ExpectedFaultNotInstalled);
            }
            ProcessId = checked((int)info.ProcessId);
            Stage = "Containment";
            ProcessCreationTime = CreationTime(_process);
            long identityRetainedAt = Stopwatch.GetTimestamp();
            if (_accounting is not null)
            {
                _accounting.Root = new(ProcessId, ProcessCreationTime);
                _accounting.CaptureAndCoverAsync("after-creation", Lifetime).GetAwaiter().GetResult();
            }
            Check(IsProcessInJob(_process, _job, out bool inside));
            if (!inside || !string.Equals(ImagePath(_process), _package.ExecutablePath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Created helper identity/containment mismatch.");
            _membershipVerified = true; // Actual IsProcessInJob and retained image check above succeeded.
            if (_accounting is not null)
            {
                var file = _package.Manifest.Files.Single(entry => entry.Path == _package.Manifest.Executable);
                _accounting.RecordLaunch(new(_accounting.Binding, new(ProcessId, ProcessCreationTime), _package.ExecutablePath,
                    file.Sha256, _package.Manifest.HelperSubsystem, launch.Arguments, true, 0,
                    creationStartedAt, creationReturnedAt, identityRetainedAt, Stopwatch.GetTimestamp()));
            }
            Emit("after-creation", [new(ProcessId, ProcessCreationTime)]);
            PauseAt(ContainmentCase.ParentDeathAfterCreation);
            if (_accounting is not null) _accounting.CaptureAndCoverAsync("before-resume", Lifetime).GetAwaiter().GetResult();
            Emit("before-resume", [new(ProcessId, ProcessCreationTime)]); PauseAt(ContainmentCase.ParentDeathBeforeResume);
            Stage = "Resume";
            caller.ThrowIfCancellationRequested(); Lifetime.ThrowIfCancellationRequested();
            if (ResumeThread(_thread) == uint.MaxValue) Check(false);
            Emit("resumed", [new(ProcessId, ProcessCreationTime)]);
        }
        finally { Marshal.FreeHGlobal(block); GC.KeepAlive(_job); GC.KeepAlive(_parent); }
    }

    private void RecordInitializationFault(InitializationSite site, int error, bool success, long started, long returned, UnsupportedAttributeInput? input = null)
    {
        if (!ContainmentCasePolicy.IsInitialization(_case) || _accounting is null) return;
        InitializationFault = InitializationOracle.Observe(_accounting.Binding, _case, site, LaunchFault, error, success, started, returned, input);
    }
    public Task CaptureInitializationPostRejectionAsync() => _accounting!.CaptureAndCoverAsync("post-rejection", Lifetime);
    private void KillUnexpectedReturned()
    {
        if (!_unexpectedReturned || _process is null || _process.IsInvalid || _process.IsClosed ||
            Interlocked.CompareExchange(ref _returnedTerminationAttempted, 1, 0) != 0) return;
        try
        {
            _returnedTerminationSucceeded = TerminateReturnedSuspendedProcess(_process, out _returnedTerminationError);
            if (_returnedTerminationError != 0 && KillError == 0) KillError = _returnedTerminationError;
        }
        finally { Volatile.Write(ref _returnedTerminationCompleted, 1); }
    }

    public Task<ReadOnlyMemory<byte>> ExchangeAsync(ReadOnlyMemory<byte> request, CancellationToken token)
    {
        if (Interlocked.Exchange(ref _busy, 1) != 0) throw new InvalidOperationException("Only one helper request may be outstanding.");
        var task = ExchangeCoreAsync(request, token); _io = task; return task;
    }

    private async Task<ReadOnlyMemory<byte>> ExchangeCoreAsync(ReadOnlyMemory<byte> request, CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, Lifetime);
        try
        {
            var pipe = _pipe ?? throw new InvalidOperationException("No owned pipe.");
            if (!_connected)
            {
                Stage = "PipePeer";
                await pipe.WaitForConnectionAsync(linked.Token).ConfigureAwait(false);
                Check(GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint pid));
                uint expected = (uint)ProcessId + (_case == ContainmentCase.PeerPidMismatch ? 1u : 0u);
                Check(ProcessIdToSessionId((uint)Environment.ProcessId, out uint ourSession));
                Check(ProcessIdToSessionId(pid, out uint peerSession));
                bool actualSessionsMatch = peerSession == ourSession;
                bool actualPeerMatchesRoot = _process is not null && GetProcessId(_process) == pid && pid == ProcessId;
                bool retainedRootAlive = _process is not null && WaitForSingleObject(_process, 0) == 258;
                if (_case == ContainmentCase.PeerSessionMismatch) ourSession++;
                var peerFailure = pid != expected || !actualPeerMatchesRoot || !retainedRootAlive ? HelperRejectionReason.PeerPidMismatch :
                    peerSession != ourSession ? HelperRejectionReason.PeerSessionMismatch : HelperRejectionReason.None;
                if (ContainmentCasePolicy.IsPeer(_case))
                {
                    if (!actualPeerMatchesRoot || !retainedRootAlive || !actualSessionsMatch)
                        throw new HelperRejectionException(HelperRejectionReason.ExpectedFaultNotInstalled);
                    long validatedAt = Stopwatch.GetTimestamp();
                    _protocolEntry = new(_accounting!.Binding, new(ProcessId, ProcessCreationTime), RootFaultSite.OwnerPipePeer,
                        validatedAt, Stopwatch.GetTimestamp(), true, actualPeerMatchesRoot, actualSessionsMatch,
                        retainedRootAlive, pid == expected, peerSession == ourSession);
                    if (peerFailure != HelperRejectionReason.None)
                        _protocolObservation = new(_accounting.Binding, peerFailure, Stage, Stopwatch.GetTimestamp());
                }
                if (peerFailure != HelperRejectionReason.None) throw new HelperRejectionException(peerFailure);
                Milestones |= HelperMilestone.PeerFactsChecked;
                Stage = "AdmissionPrefix";
                await ClientFirstAdmission.ReadThenVerifySidAsync(pipe, () =>
                {
                    Milestones |= HelperMilestone.ClientPrefixRead;
                    Stage = "AdmissionSid";
                    string? peerSid = null;
                    try { pipe.RunAsClient(() => { using var identity = WindowsIdentity.GetCurrent(true); peerSid = identity?.User?.Value; }); }
                    catch (Exception error)
                    {
                        int code = error is System.ComponentModel.Win32Exception native ? native.NativeErrorCode :
                            (error.HResult & unchecked((int)0xffff0000)) == unchecked((int)0x80070000) ? error.HResult & 0xffff : 0;
                        throw new HelperRejectionException(HelperRejectionReason.PeerSidUnavailable, code);
                    }
                    using var current = WindowsIdentity.GetCurrent();
                    if (peerSid != current.User?.Value) throw new HelperRejectionException(HelperRejectionReason.PeerSidMismatch);
                    Milestones |= HelperMilestone.SidVerified;
                }, linked.Token).ConfigureAwait(false);
                _connected = true;
            }
            Stage = "Control";
            var packet = HelperControlPacket.Decode(request);
            if (_accounting is not null && packet.Kind == HelperControlKind.Inspect)
                await _accounting.CaptureAndCoverAsync("pre-inspect", linked.Token).ConfigureAwait(false);
            long writeStarted = Stopwatch.GetTimestamp();
            await ControlFrame.WriteAsync(pipe, request, linked.Token).ConfigureAwait(false);
            Milestones |= packet.Kind == HelperControlKind.Hello ? HelperMilestone.HelloSent : HelperMilestone.InspectSent;
            if (packet.Kind == HelperControlKind.Inspect) _stopState!.RecordInspectWrite(writeStarted, Stopwatch.GetTimestamp());
            else { _helloWriteStartedAt = writeStarted; _helloWrittenAt = Stopwatch.GetTimestamp(); }
            if (packet.Kind == HelperControlKind.Inspect)
            {
                Emit("inspection-request", DescribeJobChildren());
                if (_case == ContainmentCase.Cancellation)
                {
                    _stopState!.ScheduleCancellation(Stopwatch.GetTimestamp());
                    _cancelInjection = new Timer(_ =>
                    {
                        _stopState.RecordCancellationFire(Stopwatch.GetTimestamp());
                        Stop(StopTrigger.CancellationInjection);
                    }, null, TimeSpan.FromMilliseconds(Math.Ceiling(Math.Max(0, (_stopState.CancellationDueAt - Stopwatch.GetTimestamp()) * 1000d / Stopwatch.Frequency))), Timeout.InfiniteTimeSpan);
                }
            }
            ReadOnlyMemory<byte> response;
            try
            {
                response = await ControlFrame.ReadAsync(pipe, linked.Token).ConfigureAwait(false);
                HelperReplyValidator.Validate(packet, HelperControlPacket.Decode(response));
            }
            catch (HelperRejectionException error)
            { ObserveProtocolFault(error.Reason); throw; }
            catch (InvalidDataException)
            { ObserveProtocolFault(HelperRejectionReason.InvalidControlFrame); throw; }
            catch (EndOfStreamException)
            { ObserveProtocolFault(HelperRejectionReason.PeerExited); throw; }
            Milestones |= packet.Kind == HelperControlKind.Hello ? HelperMilestone.HelloAccepted : HelperMilestone.InspectAccepted;
            if (packet.Kind == HelperControlKind.Inspect)
            {
                if (_accounting is not null)
                {
                    if (ContainmentCasePolicy.HasDescendant(_case)) _accounting.ReadDescendant();
                    await _accounting.CaptureAndCoverAsync("post-inspect", linked.Token).ConfigureAwait(false);
                    await _accounting.CaptureAndCoverAsync("pre-stop", linked.Token).ConfigureAwait(false);
                }
                Emit("before-native-permit", DescribeJobChildren());
                PauseAt(ContainmentCase.ParentDeathBeforeNativePermit); // No permit exists/sent.
            }
            return response;
        }
        finally { Volatile.Write(ref _busy, 0); }
    }

    private void ObserveProtocolFault(HelperRejectionReason reason)
    {
        if (ContainmentCasePolicy.IsProtocol(_case) && _accounting is not null)
            _protocolObservation ??= new(_accounting.Binding, reason, Stage, Stopwatch.GetTimestamp());
    }

    private void PauseAt(ContainmentCase point)
    {
        if (_case == point) _lifetime.Token.WaitHandle.WaitOne(); // Parent watchdog is independent.
        Lifetime.ThrowIfCancellationRequested();
    }

    private void Watch()
    {
        var remaining = TimeSpan.FromSeconds(20) - Stopwatch.GetElapsedTime(_armedAt);
        // Round upwards; the fixed original due tick is never advanced or reset.
        int milliseconds = remaining > TimeSpan.Zero ? checked((int)Math.Ceiling(remaining.TotalMilliseconds)) : 0;
        int signalled = WaitHandle.WaitAny([_terminate.WaitHandle, _shutdown.WaitHandle], milliseconds);
        if (signalled == 1) return;
        if (signalled == WaitHandle.WaitTimeout) Stop(StopTrigger.WorkDeadline);
    }

    private void KillOwnedJob()
    {
        _terminationLatch?.Mark(Interlocked.Read(ref _terminationAt)); // Publish BEFORE any termination call.
        if (_job is not null && !_job.IsInvalid && !_job.IsClosed)
            KillError = TerminateJobObject(_job, 0x504f33) ? 0 : Marshal.GetLastWin32Error();
    }

    private void Stop(StopTrigger trigger)
    {
        // First trigger is immutable; duplicate/racing callbacks never reset the reap clock.
        if (_stopState is null || !_stopState.TryStop(trigger, Stopwatch.GetTimestamp())) return;
        Interlocked.Exchange(ref _terminationAt, _stopState.First!.Timestamp);
        DeadlineExpired = trigger == StopTrigger.WorkDeadline;
        _terminate.Set();
        KillOwnedJob(); KillUnexpectedReturned(); // No JSON, acknowledgement or worker dependency on this path.
        _ = _lifetime.CancelAsync();
        try { _pipe?.Dispose(); } catch (IOException) { }
    }

    public void RequestTermination()
    {
        if (Volatile.Read(ref _released) != 0) return;
        Stop(StopTrigger.ExplicitStop);
    }

    public async Task WaitForTreeExitAsync(CancellationToken token)
    {
        if (ReapFaultEnabled) { await Task.Delay(Timeout.InfiniteTimeSpan, token).ConfigureAwait(false); return; }
        while ((_process is not null && WaitForSingleObject(_process, 0) != 0) || (_job is not null && !_job.IsInvalid && JobProcesses(_job).Length != 0))
            await Task.Delay(20, token).ConfigureAwait(false);
        if (_io is not null)
        {
            try { await _io.WaitAsync(token).ConfigureAwait(false); }
            catch (Exception) when (!token.IsCancellationRequested) { } // Expected pipe abort, not an undrained task.
        }
        long ioDrainedAt = Stopwatch.GetTimestamp(), timerDrainedAt = 0;
        if (_cancelInjection is not null)
        {
            await _cancelInjection.DisposeAsync().AsTask().WaitAsync(token).ConfigureAwait(false);
            _cancelInjection = null;
            timerDrainedAt = Stopwatch.GetTimestamp();
        }
        if (_unexpectedReturned)
        {
            while (Volatile.Read(ref _returnedTerminationCompleted) == 0) await Task.Delay(1, token).ConfigureAwait(false);
            if (_returnedTerminationSucceeded != true) throw new IOException("Owned returned-process termination was not confirmed.");
        }
        if (KillError != 0) throw new InvalidDataException("Job termination could not be confirmed.");
        if (_process is not null)
        {
            Check(GetExitCodeProcess(_process, out uint exit));
            if (exit == 259) throw new InvalidDataException("Root exit was not established.");
            ActualExitCode = unchecked((int)exit);
            Milestones |= HelperMilestone.RootExited;
        }
        if (_accounting is not null && ContainmentCasePolicy.IsBlocked(_case))
        {
            BlockedHelperEntry? helper = null;
            try { helper = AccountingFiles.Read<BlockedHelperEntry>(Path.Combine(_evidenceDirectory!, "helper-fault-entry.json")); }
            catch (Exception) { } // Missing/partial/wrong evidence remains nonqualifying; cleanup continues.
            _accounting.RecordBlockedControl(_stopState!.Trace(_accounting.Binding, helper, _terminationLatch!.Read(), ioDrainedAt, timerDrainedAt));
        }
        if (_accounting is not null && ContainmentCasePolicy.IsProtocol(_case))
        {
            if (!ContainmentCasePolicy.IsPeer(_case))
            {
                try { _protocolEntry = AccountingFiles.Read<RootFaultEntry>(Path.Combine(_evidenceDirectory!, "protocol-fault-entry.json")); }
                catch (Exception) { } // Missing proof never excuses an unexpected cause; finish physical cleanup.
            }
            var stop = _stopState!.Trace(_accounting.Binding, null, _terminationLatch!.Read(), ioDrainedAt, timerDrainedAt);
            _accounting.RecordProtocolControl(new(_accounting.Binding, stop, _helloWriteStartedAt, _helloWrittenAt, _protocolEntry, _protocolObservation));
        }
        if (_accounting is not null && ContainmentCasePolicy.IsInitialization(_case) && _initializationStart is not null)
        {
            ReturnedProcessCleanup? unexpected = _unexpectedReturned ? new(true, true, _unexpectedIdentity, _unexpectedMembership,
                _returnedTerminationAttempted != 0, _returnedTerminationError, _process is not null && WaitForSingleObject(_process, 0) == 0, ActualExitCode, _returnedTerminationSucceeded) : null;
            _accounting.RecordInitialization(new(_initializationStart, InitializationFault,
                _stopState!.Trace(_accounting.Binding, null, _terminationLatch!.Read(), ioDrainedAt, timerDrainedAt),
                ProcessId == 0 && _process is null && _thread is null, unexpected));
        }
        if (_accounting is not null)
            await _accounting.CompleteCleanupAsync(true, () =>
            {
                _thread?.Dispose(); _thread = null;
                _process?.Dispose(); _process = null;
            }, token).ConfigureAwait(false);
        if (_job is not null && JobProcesses(_job).Length != 0)
            throw new InvalidDataException("Final physical Job emptiness was not confirmed.");
        _treeReaped = true;
        _reapedAt = Stopwatch.GetTimestamp();
    }

    public void ReleaseHandles()
    {
        if (!_treeReaped) throw new InvalidOperationException("The owned tree has not been reaped.");
        if (Interlocked.Exchange(ref _released, 1) != 0) return;
        _shutdown.Set();
        if (_watchdog is not null && !_watchdog.Join(1000)) { Volatile.Write(ref _released, 0); throw new IOException("The helper watchdog did not exit."); }
        _caller.Dispose(); _cancelInjection?.Dispose(); _pipe?.Dispose(); _thread?.Dispose(); _process?.Dispose(); _parent?.Dispose(); _job?.Dispose();
        _shutdown.Dispose(); _terminate.Dispose(); _lifetime.Dispose();
        _terminationLatch?.Dispose();
        _package.Dispose();
        _accounting?.Released(true);
    }

    private void Emit(string name, InertProcessIdentity[] children)
    {
        var checkpoint = new ContainmentCheckpoint(name, _ownerIdentity ?? throw new InvalidOperationException("Missing owner identity."),
            children, Stopwatch.GetTimestamp(), _armedAt, Interlocked.Read(ref _terminationAt), _terminate.IsSet, DeadlineExpired,
            OwnerStartedAt: _ownerStartedAt, PreResumeMembershipVerified: _membershipVerified, JobOwnerHandleNonInheritable: _inheritanceVerified,
            InheritedParentHandleVerified: _inheritanceVerified, InventoryKind: InventoryKind.CompleteJobSnapshot);
        _phase(checkpoint);
        if (ContainmentCasePolicy.IsDeath(_case) && name == ContainmentCasePolicy.DeathPhase(_case))
        {
            var snapshot = _accounting?.LatestSnapshot ?? throw new InvalidDataException("Missing death inventory.");
            AccountingFiles.Write(_evidenceDirectory!, "instrumented-death-point", new InstrumentedDeathPoint(_accounting!.Binding, checkpoint, snapshot.Sequence));
        }
    }

    private InertProcessIdentity[] DescribeJobChildren()
    {
        return JobProcesses(_job!).Select(pid =>
        {
            if (pid == ProcessId) return new InertProcessIdentity(ProcessId, ProcessCreationTime);
            using var handle = OpenProcess(QueryAndSynchronize, false, pid); Valid(handle);
            Check(IsProcessInJob(handle, _job!, out bool inside));
            if (!inside) throw new InvalidDataException("Checkpoint child is not owned by the Job.");
            return new InertProcessIdentity(checked((int)pid), CreationTime(handle));
        }).ToArray();
    }

    private sealed class CreationAttributes : IDisposable
    {
        public nint Pointer { get; private set; }
        private nint _jobs, _handles; private bool _initialized;
        public CreationAttributes(SafeFileHandle job, SafeFileHandle parent, ContainmentCase fault, InertLaunchDescriptor launch,
            Action<InitializationSite, int, bool, long, long, UnsupportedAttributeInput?> observed)
        {
            try
            {
                if (launch.JobHandle != job.DangerousGetHandle() || launch.ParentHandle != parent.DangerousGetHandle() ||
                    launch.Arguments.Parent.ProcessId != GetProcessId(parent) || launch.Arguments.Parent.CreationTime != CreationTime(parent))
                    throw new InvalidDataException("Launch handle identity changed.");
                Check(GetHandleInformation(job, out uint jobFlags));
                Check(GetHandleInformation(parent, out uint parentFlags));
                if ((jobFlags & 1) != 0 || (parentFlags & 1) == 0) throw new InvalidDataException("Invalid creation handle inheritance.");
                nuint size = 0; InitializeProcThreadAttributeList(0, 2, 0, ref size);
                if (size == 0 || size > 65536) throw new InvalidDataException("Invalid creation attribute capacity.");
                Pointer = Marshal.AllocHGlobal((int)size);
                Check(InitializeProcThreadAttributeList(Pointer, 2, 0, ref size)); _initialized = true;
                _jobs = Marshal.AllocHGlobal(IntPtr.Size); _handles = Marshal.AllocHGlobal(IntPtr.Size);
                nint jobValue = fault == ContainmentCase.ContainmentFailure ? 1 : launch.JobHandle;
                Marshal.WriteIntPtr(_jobs, jobValue);
                Marshal.WriteIntPtr(_handles, fault == ContainmentCase.InheritanceFailure ? 0 : launch.ParentHandle);
                if (Marshal.ReadIntPtr(_handles) != parent.DangerousGetHandle())
                {
                    long tick = Stopwatch.GetTimestamp(); observed(InitializationSite.ManagedHandleListGuard, 0, false, tick, tick, null);
                    throw new HelperRejectionException(HelperRejectionReason.InvalidInheritedHandleList);
                }
                nuint attribute = fault == ContainmentCase.AttributeFailure ? (nuint)InitializationOracle.UnsupportedAttributeKey : JobList;
                uint updateFlags = 0; nuint valueBytes = (nuint)IntPtr.Size; nint previousValue = 0, returnSize = 0;
                var input = fault == ContainmentCase.AttributeFailure ? new UnsupportedAttributeInput((ulong)attribute,
                    updateFlags, (int)valueBytes, _initialized, Marshal.ReadIntPtr(_jobs) == launch.JobHandle,
                    previousValue == 0 && returnSize == 0) : null;
                long updateStarted = Stopwatch.GetTimestamp();
                bool accepted = UpdateProcThreadAttribute(Pointer, updateFlags, attribute, _jobs, valueBytes, previousValue, returnSize);
                int updateError = accepted ? 0 : Marshal.GetLastWin32Error();
                if (fault == ContainmentCase.AttributeFailure)
                {
                    observed(InitializationSite.UnknownAttributeUpdate, updateError, accepted, updateStarted, Stopwatch.GetTimestamp(), input);
                    throw new HelperRejectionException(accepted ? HelperRejectionReason.ExpectedFaultNotInstalled : HelperRejectionReason.UnknownCreationAttributeRejected, updateError);
                }
                Check(accepted);
                Check(UpdateProcThreadAttribute(Pointer, 0, HandleList, _handles, (nuint)IntPtr.Size, 0, 0));
            }
            catch { Dispose(); throw; }
        }
        public void Dispose()
        {
            if (_initialized) { DeleteProcThreadAttributeList(Pointer); _initialized = false; }
            if (Pointer != 0) { Marshal.FreeHGlobal(Pointer); Pointer = 0; }
            if (_jobs != 0) { Marshal.FreeHGlobal(_jobs); _jobs = 0; }
            if (_handles != 0) { Marshal.FreeHGlobal(_handles); _handles = 0; }
        }
    }
}
