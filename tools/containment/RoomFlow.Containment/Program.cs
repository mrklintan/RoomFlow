using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32.SafeHandles;
using RoomFlow.AirPlay.Containment;
using RoomFlow.AirPlay.Helper;

[assembly: SupportedOSPlatform("windows")]

namespace RoomFlow.Containment;

internal static class Program
{
    private static readonly JsonSerializerOptions ObservationJson = new()
    { MaxDepth = 12, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, Converters = { new JsonStringEnumConverter(allowIntegerValues: false) } };
    private const string ExecutionFlag = "--execute-reviewed-inert-package";
    public static async Task<int> Main(string[] args)
    {
        try
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) || IntPtr.Size != 8) return 2;
            if (args is ["--leaf"]) return 2; // v3 has no assigned leaf role.
            if (args.Length == 7 && args[0] == "--helper") return await HelperAsync(args);
            if (args.Length == 7 && args[6] == ExecutionFlag)
            {
                if (args[0] == "--owner") return await OwnerAsync(args);
                if (args[0] == "--observe") return await ObserveAsync(args);
            }
            return 2;
        }
        catch (Exception) { return 2; } // No application console IO or raw exception output.
    }

    private static async Task<int> HelperAsync(string[] args)
    {
        string pipeName = args[1];
        if (!pipeName.StartsWith("RoomFlow-P03-", StringComparison.Ordinal) || pipeName.Length != 45) return 2;
        var fault = ContainmentArguments.ParseCase(args[4]);
        if (!ContainmentCasePolicy.Allowed(fault) || ContainmentCasePolicy.IsInitialization(fault)) return 2;
        using var parent = new SafeFileHandle(new nint(long.Parse(args[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture)), true);
        uint parentPid = uint.Parse(args[3], CultureInfo.InvariantCulture);
        if (parent.IsInvalid || WindowsContainmentNative.GetProcessId(parent) != parentPid ||
            WindowsContainmentNative.WaitForSingleObject(parent, 0) != 258 ||
            !string.Equals(Environment.ProcessPath, Path.GetFullPath(args[5]), StringComparison.OrdinalIgnoreCase)) return 2;
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        try { await pipe.ConnectAsync(5000, limit.Token); }
        catch (UnauthorizedAccessException) when (fault == ContainmentCase.AclMismatch) { return 23; }
        if (!WindowsContainmentNative.GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint serverPid) || serverPid != parentPid ||
            WindowsContainmentNative.WaitForSingleObject(parent, 0) != 258) return 2;
        await ClientFirstAdmission.SendAsync(pipe, limit.Token); // Public prefix before any server nonce/SID impersonation.
        var hello = HelperControlPacket.Decode(await ControlFrame.ReadAsync(pipe, limit.Token));
        if (hello.ProcessId != Environment.ProcessId || hello.RequestId != 1 || hello.Kind != HelperControlKind.Hello) return 2;
        long helloValidatedAt = Stopwatch.GetTimestamp();
        var response = fault switch
        {
            ContainmentCase.WrongNonce => hello with { SessionId = DifferentSession(hello.SessionId) },
            ContainmentCase.WrongRequest => hello with { RequestId = 5 },
            ContainmentCase.WrongPid => hello with { ProcessId = hello.ProcessId + 1 },
            _ => hello
        };
        if (ContainmentCasePolicy.IsProtocol(fault) && !ContainmentCasePolicy.IsPeer(fault) && fault != ContainmentCase.ChildCrash)
        {
            bool mutation = fault switch
            {
                ContainmentCase.MalformedControl => true, // The fixed malformed frame is written immediately below.
                ContainmentCase.WrongNonce => response.SessionId != hello.SessionId && response.RequestId == hello.RequestId && response.ProcessId == hello.ProcessId && response.Kind == hello.Kind,
                ContainmentCase.WrongRequest => response.RequestId == 5 && response.SessionId == hello.SessionId && response.ProcessId == hello.ProcessId && response.Kind == hello.Kind,
                ContainmentCase.WrongPid => response.ProcessId == hello.ProcessId + 1 && response.RequestId == hello.RequestId && response.SessionId == hello.SessionId && response.Kind == hello.Kind,
                _ => false
            };
            RecordHelperProtocolEntry(args, fault, RootFaultSite.HelperHelloReply, helloValidatedAt, mutation);
        }
        if (fault == ContainmentCase.MalformedControl)
        {
            await pipe.WriteAsync(new byte[] { 1, 0, 0, 0, 0xff }, limit.Token); await pipe.FlushAsync(limit.Token);
            await Task.Delay(Timeout.InfiniteTimeSpan, limit.Token); return 2;
        }
        await ControlFrame.WriteAsync(pipe, response.Encode(), limit.Token);
        var inspect = HelperControlPacket.Decode(await ControlFrame.ReadAsync(pipe, limit.Token));
        if (inspect.SessionId != hello.SessionId || inspect.RequestId != 2 || inspect.ProcessId != Environment.ProcessId || inspect.Kind != HelperControlKind.Inspect) return 2;
        if (fault == ContainmentCase.ChildCrash)
        {
            RecordHelperProtocolEntry(args, fault, RootFaultSite.HelperInspectExit, Stopwatch.GetTimestamp(), true);
            // Self-exit atomically closes the pipe with exit17; disposing it before returning
            // would let owner cleanup race and replace the intended exit with0x504F33.
            Environment.Exit(17);
            return 17;
        }
        if (fault is ContainmentCase.Deadline or ContainmentCase.Cancellation)
        {
            long validated = Stopwatch.GetTimestamp();
            var binding = AccountingFiles.Read<AccountingBinding>(Path.Combine(args[6], "accounting-start.json"));
            InertProcessIdentity root;
            using (var self = WindowsContainmentNative.OpenProcess(WindowsContainmentNative.QueryAndSynchronize, false, (uint)Environment.ProcessId))
            {
                if (self.IsInvalid) return 2;
                root = new(Environment.ProcessId, WindowsContainmentNative.CreationTime(self));
            }
            // Compare retained parent facts and run/case policy; no nonce or raw handle is recorded.
            if (binding.Owner.ProcessId != parentPid || binding.Owner.CreationTime != WindowsContainmentNative.CreationTime(parent) ||
                binding.Schema != ProcessAccountingContract.Schema || !ContainmentCasePolicy.ValidRequest(binding.Request) ||
                binding.Request.Case != fault.ToString() || binding.JobGeneration == Guid.Empty) return 2;
            AccountingFiles.Write(args[6], "helper-fault-entry", new BlockedHelperEntry(binding, root,
                validated, Stopwatch.GetTimestamp(), 30000));
            Thread.Sleep(30000); // Deliberately ignore pipe/cancellation; Job owner must terminate us.
            return 2;
        }
        if (fault is ContainmentCase.Descendant or ContainmentCase.ParentDeathBeforeNativePermit)
        {
            var start = new ProcessStartInfo(args[5]) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = Path.GetDirectoryName(args[5])! };
            start.ArgumentList.Add("--leaf");
            using var child = Process.Start(start) ?? throw new IOException("Could not create inert descendant.");
        }
        await ControlFrame.WriteAsync(pipe, (inspect with { Kind = HelperControlKind.Inspected }).Encode(), limit.Token);
        // No activation permit, codec/network/capture operation or input audio exists.
        await Task.Delay(Timeout.InfiniteTimeSpan, limit.Token); return 2;
    }

    private static Guid DifferentSession(Guid session)
    {
        byte[] bytes = session.ToByteArray(); bytes[0] ^= 1; return new(bytes);
    }

    private static void RecordHelperProtocolEntry(string[] args, ContainmentCase fault, RootFaultSite site, long validatedAt, bool mutation)
    {
        var launch = AccountingFiles.Read<InertLaunchReceipt>(Path.Combine(args[6], "launch.json"));
        var binding = launch.Binding;
        if (!mutation || binding.Schema != ProcessAccountingContract.Schema || binding.JobGeneration == Guid.Empty ||
            !ContainmentCasePolicy.ValidRequest(binding.Request) || binding.Request.Case != fault.ToString() ||
            launch.Root.ProcessId != Environment.ProcessId || launch.ImagePath != args[5] ||
            binding.Owner.ProcessId != uint.Parse(args[3], CultureInfo.InvariantCulture) || launch.Arguments.Parent != binding.Owner ||
            !InertLaunchContract.Valid(launch, binding, launch.Root, args[5], launch.Sha256, launch.BeforeResumeAt))
            throw new InvalidDataException("Protocol fault binding rejected.");
        AccountingFiles.Write(args[6], "protocol-fault-entry", new RootFaultEntry(binding, launch.Root, site,
            validatedAt, Stopwatch.GetTimestamp(), mutation, false, false, false, false, false));
    }

    private static async Task<int> OwnerAsync(string[] args)
    {
        long ownerStartedAt = Stopwatch.GetTimestamp();
        var finished = new ManualResetEventSlim();
        var failSafe = new Thread(() =>
        {
            if (!finished.Wait(TimeSpan.FromSeconds(30))) WindowsContainmentNative.TerminateCurrentProcess(99);
        }) { IsBackground = true, Name = "Inert owner maximum lifetime" };
        failSafe.Start();
        try
        {
            var package = new PinnedContainmentPackage(args[1], args[2], args[3]);
            if (package.Manifest.WindowsBuild != Environment.OSVersion.VersionString) throw new PlatformNotSupportedException("Windows build differs from the reviewed package.");
            string output = package.RequireEvidenceDirectory(args[5]);
            var fault = ContainmentArguments.ParseCase(args[4]);
            if (!ContainmentCasePolicy.Allowed(fault)) { package.Dispose(); return 2; }
            if (fault == ContainmentCase.HashMismatch)
            {
                string wrong = (args[2][0] == '0' ? "1" : "0") + args[2][1..];
                try { using var invalid = new PinnedContainmentPackage(args[1], wrong, args[3]); }
                catch (InvalidDataException)
                { package.Dispose(); Write(output, "result", new ContainmentOwnerResult("PackageRejected", true, false, false, false, 0, FailureReason: HelperRejectionReason.ManifestPinMismatch)); return 0; }
                package.Dispose(); return 2;
            }
            void Phase(ContainmentCheckpoint checkpoint) => Write(output, checkpoint.Phase, checkpoint with { OwnerStartedAt = ownerStartedAt });
            using var incompatibleHost = fault == ContainmentCase.NestingFailure ? WindowsContainmentNative.ApplyIncompatibleHostJob() : null;
            if (incompatibleHost is not null)
            {
                using var self = WindowsContainmentNative.OpenProcess(WindowsContainmentNative.QueryAndSynchronize, false, (uint)Environment.ProcessId);
                Phase(new("incompatible-host-job-ready", new(Environment.ProcessId, WindowsContainmentNative.CreationTime(self)),
                    [], Stopwatch.GetTimestamp(), 0, 0, false, false));
            }
            var owner = new WindowsContainmentOwner();
            var result = await owner.RunAsync(package, fault, output, Phase, CancellationToken.None);
            Write(output, "result", result);
            return result.Reaped ? 0 : 3;
        }
        finally { finished.Set(); failSafe.Join(1000); }
    }

    private static async Task<int> ObserveAsync(string[] args)
    {
        var fault = ContainmentArguments.ParseCase(args[4]);
        if (!ContainmentCasePolicy.Allowed(fault)) return 2;
        using var package = new PinnedContainmentPackage(args[1], args[2], args[3]);
        if (package.Manifest.WindowsBuild != Environment.OSVersion.VersionString) return 2;
        string output = package.RequireEvidenceDirectory(args[5]);
        using var executionLock = ContainmentExecutionLock.Acquire(Path.Combine(package.Manifest.WorkspaceRoot, "artifacts", "containment-evidence", ".execution.lock"));
        var request = new AccountingRequest(Guid.NewGuid(), args[3], args[2], Environment.OSVersion.VersionString, fault.ToString(), ContainmentCasePolicy.For(fault));
        AccountingFiles.Write(output, "accounting-request", request);
        string ownerDirectory = Path.Combine(output, "owner");
        var start = new ProcessStartInfo(package.ExecutablePath)
        { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = package.DirectoryPath };
        foreach (string value in new[] { "--owner", args[1], args[2], args[3], fault.ToString(), ownerDirectory, ExecutionFlag }) start.ArgumentList.Add(value);
        start.Environment.Clear();
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string tmp = Path.Combine(output, "observer-tmp"); Directory.CreateDirectory(tmp);
        foreach (var pair in new Dictionary<string, string> { ["SystemRoot"] = windows, ["windir"] = windows,
            ["TEMP"] = tmp, ["TMP"] = tmp, ["DOTNET_EnableDiagnostics"] = "0", ["COMPlus_EnableDiagnostics"] = "0" }) start.Environment.Add(pair.Key, pair.Value);
        using var owner = Process.Start(start) ?? throw new IOException("Could not start inert owner.");
        using var ownerHandle = new SafeFileHandle(owner.SafeHandle.DangerousGetHandle(), false);
        var ownerIdentity = new InertProcessIdentity(owner.Id, WindowsContainmentNative.CreationTime(ownerHandle));
        var handles = new Dictionary<InertProcessIdentity, SafeFileHandle>();
        var observedImages = new Dictionary<InertProcessIdentity, string?>();
        var coverage = new List<CoverageReceipt>();
        AccountingBinding? binding = null;
        ObserverTerminalReceipt? terminal = null;
        int next = 0; bool failed = false, forcedOwnerCleanup = false;
        var diagnostics = new ObserverDiagnostics();
        var elapsed = Stopwatch.StartNew();
        try
        {
            while (!owner.HasExited && elapsed.Elapsed < TimeSpan.FromSeconds(35))
            {
                diagnostics.Mark(ObserverStage.Poll);
                string bindingPath = Path.Combine(ownerDirectory, "accounting-start.json");
                if (binding is null && File.Exists(bindingPath))
                {
                    diagnostics.Mark(ObserverStage.BindingRead);
                    binding = AccountingFiles.Read<AccountingBinding>(bindingPath);
                    diagnostics.Mark(ObserverStage.BindingValidation);
                    if (binding.Schema != ProcessAccountingContract.Schema || binding.Request != request || binding.Owner != ownerIdentity || binding.JobGeneration == Guid.Empty)
                        throw new InvalidDataException("Observer accounting binding rejected.");
                }
                string snapshotPath = Path.Combine(ownerDirectory, $"snapshot-{next:D2}.json");
                if (binding is not null && terminal is null && File.Exists(snapshotPath))
                {
                    diagnostics.Mark(ObserverStage.SnapshotValidation);
                    if (next >= ProcessAccountingContract.MaxSnapshots - 1) throw new InvalidDataException("Observer snapshot capacity rejected.");
                    diagnostics.Mark(ObserverStage.SnapshotRead);
                    var snapshot = AccountingFiles.Read<JobSnapshot>(snapshotPath);
                    diagnostics.Mark(ObserverStage.SnapshotValidation);
                    if (snapshot.Binding != binding || snapshot.Sequence != next || snapshot.Members.Length > 4 || snapshot.Ledger.Length > 4)
                        throw new InvalidDataException("Observer snapshot binding rejected.");
                    diagnostics.Mark(ObserverStage.CoverageCollection);
                    var rows = new List<ObserverCoverage>();
                    foreach (var target in snapshot.Members)
                    {
                        InertProcessIdentity? actual = null; string? image = null; int? parent = null;
                        int nativeError = 0; var wait = ProcessWaitState.Missing;
                        var reason = AccountingReason.ObserverCoverageMissing;
                        var imageStatus = ImageEvidenceStatus.Unavailable; string? hash = null;
                        if (target.Identity is not null && target.MembershipVerified && target.Identity.ProcessId == target.ObservedPid &&
                            target.Identity.CreationTime >= ownerIdentity.CreationTime)
                        {
                            try
                            {
                                if (!handles.TryGetValue(target.Identity, out var handle))
                                {
                                    handle = WindowsContainmentNative.OpenProcess(WindowsContainmentNative.QueryAndSynchronize, false, (uint)target.ObservedPid);
                                    try
                                    {
                                        if (handle.IsInvalid) throw new System.ComponentModel.Win32Exception();
                                        actual = new((int)WindowsContainmentNative.GetProcessId(handle), WindowsContainmentNative.CreationTime(handle));
                                        if (actual != target.Identity) throw new InvalidDataException("Observer identity changed.");
                                        handles.Add(actual, handle); handle = null!;
                                    }
                                    finally { handle?.Dispose(); }
                                }
                                handle = handles[target.Identity];
                                actual = target.Identity;
                                image = WindowsContainmentNative.ImagePath(handle);
                                observedImages[target.Identity] = image;
                                parent = WindowsContainmentNative.ParentPidOf(target.ObservedPid);
                                uint state = WindowsContainmentNative.WaitForSingleObject(handle, 0);
                                wait = state == 258 ? ProcessWaitState.Alive : state == 0 ? ProcessWaitState.Exited : ProcessWaitState.Failed;
                                bool pinned = image == package.ExecutablePath && ProcessAccountingContract.IsLocalImagePath(image);
                                imageStatus = pinned ? ImageEvidenceStatus.PinnedLockedPayload :
                                    ProcessAccountingContract.IsLocalImagePath(image) ? ImageEvidenceStatus.NotReadUnreviewedImage : ImageEvidenceStatus.RejectedPath;
                                hash = pinned ? package.Manifest.Files.Single(file => file.Path == package.Manifest.Executable).Sha256 : null;
                                reason = wait == ProcessWaitState.Alive && image == target.ImagePath && parent == target.ParentPid ?
                                    AccountingReason.None : AccountingReason.IdentityMismatch;
                            }
                            catch (Exception e)
                            { reason = AccountingReason.ObserverCoverageMissing; nativeError = e is System.ComponentModel.Win32Exception native ? native.NativeErrorCode : 0; }
                        }
                        rows.Add(new(target, actual, image, imageStatus, hash, wait, Stopwatch.GetTimestamp(), reason, nativeError, parent));
                    }
                    var receipt = new CoverageReceipt(binding, next, rows.ToArray(), handles.Keys.ToArray(), rows.Count(row => row.Reason != AccountingReason.None), Stopwatch.GetTimestamp());
                    diagnostics.Mark(ObserverStage.CoverageWrite);
                    coverage.Add(receipt); AccountingFiles.Write(ownerDirectory, $"coverage-{next:D2}", receipt); next++;
                }
                string exitsPath = Path.Combine(ownerDirectory, "owner-exits.json");
                if (binding is not null && terminal is null && File.Exists(exitsPath))
                {
                    diagnostics.Mark(ObserverStage.ExitRead);
                    var exits = AccountingFiles.Read<OwnerExitReceipt>(exitsPath);
                    diagnostics.Mark(ObserverStage.ExitValidation);
                    if (exits.Binding != binding || exits.Ledger.Length > 4) throw new InvalidDataException("Exit receipt binding rejected.");
                    // Do NOT wait for owner exit: owner is waiting for this terminal release.
                    diagnostics.Mark(ObserverStage.ExitCollection);
                    var until = Stopwatch.StartNew();
                    ProcessExitEvidence[] rows;
                    do
                    {
                        rows = handles.Select(pair => ProcessAccountingCollector.ObserveExit(pair.Key, pair.Value,
                            observedImages.GetValueOrDefault(pair.Key))).ToArray();
                        if (rows.All(row => row.Wait == ProcessWaitState.Exited) || until.Elapsed >= TimeSpan.FromMilliseconds(500)) break;
                        await Task.Delay(2);
                    } while (true);
                    int omissions = exits.Ledger.Count(row => row.Identity is null || !handles.ContainsKey(row.Identity)) +
                        rows.Count(row => row.Reason != AccountingReason.None);
                    diagnostics.Mark(ObserverStage.TerminalRelease);
                    foreach (var handle in handles.Values) handle.Dispose(); handles.Clear();
                    long released = Stopwatch.GetTimestamp();
                    terminal = new(binding, rows, omissions, true, released, Stopwatch.GetTimestamp());
                    diagnostics.Mark(ObserverStage.TerminalWrite);
                    AccountingFiles.Write(ownerDirectory, "observer-terminal", terminal);
                }
                await Task.Delay(2);
            }
            diagnostics.Mark(ObserverStage.OwnerStop);
            if (!owner.HasExited) { forcedOwnerCleanup = true; owner.Kill(false); }
            diagnostics.Mark(ObserverStage.OwnerWait);
            await owner.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception error) { failed = true; diagnostics.Capture(error); }
        finally
        {
            await diagnostics.CleanupAsync(ObserverStage.CleanupOwner, async () =>
            {
                if (!owner.HasExited)
                {
                    forcedOwnerCleanup = true; owner.Kill(false);
                    await owner.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                }
            });
            foreach (var handle in handles.Values)
                await diagnostics.CleanupAsync(ObserverStage.CleanupHandles, () =>
                {
                    handle.Dispose(); return Task.CompletedTask;
                });
            handles.Clear();
        }
        ContainmentOwnerResult? result = null;
        string resultPath = Path.Combine(ownerDirectory, "result.json");
        try
        {
            diagnostics.Mark(ObserverStage.ResultRead);
            if (File.Exists(resultPath) && new FileInfo(resultPath).Length <= 262144)
                result = JsonSerializer.Deserialize<ContainmentOwnerResult>(File.ReadAllBytes(resultPath), ObservationJson);
        }
        catch (Exception error) { failed = true; diagnostics.Capture(error); }
        string expectedHash = package.Manifest.Files.Single(file => file.Path == package.Manifest.Executable).Sha256;
        bool exited = terminal is { OmissionCount: 0 } && (ContainmentCasePolicy.IsInitialization(fault) ? terminal.Exits.Length == 0 : terminal.Exits.Length > 0) && terminal.Exits.All(row =>
            row.Wait == ProcessWaitState.Exited && row.ExitQuerySucceeded && row.Reason == AccountingReason.None);
        bool launchRecordMatches = ContainmentCasePolicy.IsInitialization(fault) && result?.Accounting?.Launch is null && !File.Exists(Path.Combine(ownerDirectory, "launch.json"));
        string launchPath = Path.Combine(ownerDirectory, "launch.json");
        if (result?.Accounting?.Launch is not null && File.Exists(launchPath))
        {
            try
            {
                diagnostics.Mark(ObserverStage.LaunchRead);
                launchRecordMatches = AccountingFiles.Read<InertLaunchReceipt>(launchPath) == result.Accounting.Launch;
            }
            catch (Exception error) { failed = true; diagnostics.Capture(error); }
        }
        bool faultRecordsMatch = fault == ContainmentCase.Inspection;
        if (ContainmentCasePolicy.IsBlocked(fault) && result?.Accounting?.BlockedControl is { } trace)
        {
            try
            {
                diagnostics.Mark(ObserverStage.FaultRead);
                bool checkpointArmsMatch = true;
                foreach (string phaseName in new[] { "creation-call-enter", "after-creation", "before-resume", "resumed", "inspection-request" })
                {
                    var checkpoint = AccountingFiles.Read<ContainmentCheckpoint>(Path.Combine(ownerDirectory, phaseName + ".json"));
                    checkpointArmsMatch &= checkpoint.Owner == ownerIdentity && checkpoint.Phase == phaseName &&
                        checkpoint.DeadlineArmedAt == trace.ArmedAt && checkpoint.FirstTerminationAt == 0 &&
                        !checkpoint.TerminationRequested && !checkpoint.DeadlineExpired && checkpoint.Timestamp < trace.First!.Timestamp;
                }
                faultRecordsMatch = checkpointArmsMatch && AccountingFiles.Read<BlockedControlTrace>(Path.Combine(ownerDirectory, "termination-transition.json")) == trace &&
                    AccountingFiles.Read<BlockedHelperEntry>(Path.Combine(ownerDirectory, "helper-fault-entry.json")) == trace.Helper;
            }
            catch (Exception error) { faultRecordsMatch = false; diagnostics.Capture(error); }
        }
        if (ContainmentCasePolicy.IsProtocol(fault) && result?.Accounting?.ProtocolControl is { } protocol)
        {
            try
            {
                diagnostics.Mark(ObserverStage.FaultRead);
                string[] checkpoints = fault == ContainmentCase.ChildCrash ?
                    ["creation-call-enter", "after-creation", "before-resume", "resumed", "inspection-request"] :
                    ["creation-call-enter", "after-creation", "before-resume", "resumed"];
                bool armsMatch = checkpoints.All(name =>
                {
                    var checkpoint = AccountingFiles.Read<ContainmentCheckpoint>(Path.Combine(ownerDirectory, name + ".json"));
                    return checkpoint.Owner == ownerIdentity && checkpoint.Phase == name && checkpoint.DeadlineArmedAt == protocol.Stop.ArmedAt &&
                        checkpoint.FirstTerminationAt == 0 && !checkpoint.TerminationRequested && !checkpoint.DeadlineExpired &&
                        checkpoint.Timestamp < protocol.Stop.First!.Timestamp;
                });
                faultRecordsMatch = armsMatch && AccountingFiles.Read<RootProtocolTrace>(Path.Combine(ownerDirectory, "protocol-transition.json")) == protocol &&
                    AccountingFiles.Read<RootFaultEntry>(Path.Combine(ownerDirectory, "protocol-fault-entry.json")) == protocol.Entry &&
                    AccountingFiles.Read<RootFaultObservation>(Path.Combine(ownerDirectory, "protocol-fault-observation.json")) == protocol.Observation;
            }
            catch (Exception error) { faultRecordsMatch = false; diagnostics.Capture(error); }
        }
        if (ContainmentCasePolicy.IsInitialization(fault) && result?.Accounting?.Initialization is { } init)
        {
            try
            {
                diagnostics.Mark(ObserverStage.FaultRead);
                faultRecordsMatch = AccountingFiles.Read<InitializationStart>(Path.Combine(ownerDirectory, "initialization-start.json")) == init.Start &&
                    AccountingFiles.Read<InitializationFault>(Path.Combine(ownerDirectory, "initialization-fault.json")) == init.Fault &&
                    AccountingFiles.Read<InitializationTrace>(Path.Combine(ownerDirectory, "initialization-transition.json")) == init;
            }
            catch (Exception error) { faultRecordsMatch = false; diagnostics.Capture(error); }
        }
        failed |= diagnostics.Failed;
        bool expected = faultRecordsMatch && launchRecordMatches && !failed && !forcedOwnerCleanup && result?.Accounting?.Binding == binding &&
            result?.Accounting?.ObserverTerminal?.ReleasedAt == terminal?.ReleasedAt && ContainmentCaseOracle.Expected(fault,
            result, exited, false, 0, false, package.ExecutablePath, expectedHash);
        string disposition = expected ? "PASS_OBSERVED_SCOPE_ONLY" : "FAIL_OR_INCOMPLETE_OBSERVATION";
        Write(output, "observation", new { Case = fault.ToString(), Source = args[3], ManifestSha256 = args[2], Disposition = disposition,
            WindowsBuild = Environment.OSVersion.VersionString, Owner = ownerIdentity, Coverage = coverage, ObserverTerminal = terminal,
            RetainedProcessesExited = exited, ForcedOwnerCleanup = forcedOwnerCleanup, ObserverFailed = failed,
            ObserverFailure = diagnostics.PrimaryFailure, ObserverCleanupFailure = diagnostics.CleanupFailure,
            JobHandleHeldByObserver = false, OwnerResult = result, Milliseconds = elapsed.ElapsedMilliseconds, NativeAudioQualified = false });
        return expected ? 0 : 4;
    }

    private static async Task<int> ObserveLegacyCasesHeldAsync(string[] args)
    {
        using var package = new PinnedContainmentPackage(args[1], args[2], args[3]);
        if (package.Manifest.WindowsBuild != Environment.OSVersion.VersionString) throw new PlatformNotSupportedException("Windows build differs from the reviewed package.");
        string output = package.RequireEvidenceDirectory(args[5]);
        using var executionLock = ContainmentExecutionLock.Acquire(Path.Combine(package.Manifest.WorkspaceRoot, "artifacts", "containment-evidence", ".execution.lock"));
        string ownerDirectory = Path.Combine(output, "owner");
        var fault = ContainmentArguments.ParseCase(args[4]);
        var start = new ProcessStartInfo(package.ExecutablePath)
        { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = package.DirectoryPath };
        foreach (string value in new[] { "--owner", args[1], args[2], args[3], args[4], ownerDirectory, ExecutionFlag }) start.ArgumentList.Add(value);
        start.Environment.Clear();
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string tmp = Path.Combine(output, "observer-tmp"); Directory.CreateDirectory(tmp);
        foreach (var pair in new Dictionary<string, string> { ["SystemRoot"] = windows, ["windir"] = windows,
            ["TEMP"] = tmp, ["TMP"] = tmp, ["DOTNET_EnableDiagnostics"] = "0", ["COMPlus_EnableDiagnostics"] = "0" }) start.Environment.Add(pair.Key, pair.Value);
        using var owner = Process.Start(start) ?? throw new IOException("Could not start inert owner.");
        using var ownerHandle = new SafeFileHandle(owner.SafeHandle.DangerousGetHandle(), false);
        long ownerCreated = WindowsContainmentNative.CreationTime(ownerHandle);
        var ownerIdentity = new InertProcessIdentity(owner.Id, ownerCreated);
        var handles = new Dictionary<InertProcessIdentity, SafeFileHandle>();
        bool killed = false, boundaryObserved = false;
        long killAt = 0, killReturnedAt = 0, latchBefore = -1, latchAfter = -1;
        ContainmentCheckpoint? selectedPhase = null;
        InertProcessObservation[] before = [], after = [];
        var elapsed = Stopwatch.StartNew();
        bool deathCase = fault is ContainmentCase.ParentDeathDuringCreation or ContainmentCase.ParentDeathAfterCreation or
            ContainmentCase.ParentDeathBeforeResume or ContainmentCase.ParentDeathBeforeNativePermit;
        string? targetPhase = fault switch
        {
            ContainmentCase.ParentDeathDuringCreation => "creation-call-enter",
            ContainmentCase.ParentDeathAfterCreation => "after-creation",
            ContainmentCase.ParentDeathBeforeResume => "before-resume",
            ContainmentCase.ParentDeathBeforeNativePermit => "before-native-permit",
            _ => null
        };
        void Capture(int parent, SafeFileHandle retainedParent)
        {
            uint wait = WindowsContainmentNative.WaitForSingleObject(retainedParent, 0);
            if (wait is not (0 or 258)) throw new IOException("Parent identity wait failed.");
            long latest = wait == 0 ? WindowsContainmentNative.ExitTime(retainedParent) : long.MaxValue;
            foreach (var handle in WindowsContainmentNative.ObserveChildren((uint)parent, package.ExecutablePath, ownerCreated, latest))
            {
                var identity = new InertProcessIdentity((int)WindowsContainmentNative.GetProcessId(handle), WindowsContainmentNative.CreationTime(handle));
                if (!handles.TryAdd(identity, handle)) handle.Dispose();
            }
        }
        InertProcessObservation[] Sample(ContainmentCheckpoint checkpoint) => checkpoint.Children.Select(identity =>
        {
            uint wait = handles.TryGetValue(identity, out var handle) ? WindowsContainmentNative.WaitForSingleObject(handle, 0) : uint.MaxValue;
            var state = !handles.ContainsKey(identity) ? ProcessWaitState.Missing : wait switch
            { 258 => ProcessWaitState.Alive, 0 => ProcessWaitState.Exited, _ => ProcessWaitState.Failed };
            return new InertProcessObservation(identity, state, Stopwatch.GetTimestamp());
        }).ToArray();
        static ContainmentCheckpoint ReadPhase(string path)
        {
            if (new FileInfo(path).Length is <= 0 or > 4096) throw new InvalidDataException("Invalid checkpoint size.");
            return JsonSerializer.Deserialize<ContainmentCheckpoint>(File.ReadAllBytes(path), ObservationJson)
                ?? throw new InvalidDataException("Invalid checkpoint.");
        }
        try
        {
            while (!owner.HasExited && elapsed.Elapsed < TimeSpan.FromSeconds(35))
            {
                Capture(owner.Id, ownerHandle);
                foreach (var identity in handles.Keys.ToArray()) Capture(identity.ProcessId, handles[identity]);
                string checkpointPath = Path.Combine(ownerDirectory, targetPhase + ".json");
                string latchPath = Path.Combine(ownerDirectory, "termination-latch.bin");
                if (deathCase && !killed && File.Exists(checkpointPath) && File.Exists(latchPath))
                {
                    var checkpoint = ReadPhase(checkpointPath);
                    using var latch = new TerminationLatch(latchPath, false);
                    before = Sample(checkpoint);
                    latchBefore = latch.Read();
                    killAt = Stopwatch.GetTimestamp();
                    bool ownerAlive = WindowsContainmentNative.WaitForSingleObject(ownerHandle, 0) == 258;
                    int required = fault == ContainmentCase.ParentDeathBeforeNativePermit ? 2 : 1;
                    boundaryObserved = ParentDeathOracle.CanInject(checkpoint, targetPhase!, ownerIdentity, required,
                        before, killAt, Stopwatch.Frequency, latchBefore, ownerAlive);
                    if (boundaryObserved)
                    {
                        selectedPhase = checkpoint;
                        owner.Kill(false); // Only retained created owner, after exact live-identity admission.
                        killReturnedAt = Stopwatch.GetTimestamp();
                        killed = true;
                        await owner.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                        latchAfter = latch.Read(); // Exclude a watchdog/Stop call racing before owner death.
                    }
                }
                await Task.Delay(2);
            }
            if (!owner.HasExited) owner.Kill(false); // Cleanup only: never counts as a qualified injection.
            await owner.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Capture(owner.Id, ownerHandle);
            foreach (var identity in handles.Keys.ToArray()) Capture(identity.ProcessId, handles[identity]);
            if (selectedPhase is not null)
            {
                do
                {
                    after = Sample(selectedPhase);
                    if (after.All(o => o.State == ProcessWaitState.Exited)) break;
                    if (Stopwatch.GetElapsedTime(killAt) >= TimeSpan.FromSeconds(3)) break;
                    await Task.Delay(10);
                } while (true);
            }
            else
            {
                var wait = Stopwatch.StartNew();
                while (handles.Values.Any(h => WindowsContainmentNative.WaitForSingleObject(h, 0) != 0) && wait.Elapsed < TimeSpan.FromSeconds(3))
                    await Task.Delay(10);
            }
            bool observedExited = handles.Values.All(h => WindowsContainmentNative.WaitForSingleObject(h, 0) == 0);
            int forcedCleanup = 0;
            if (!observedExited)
            {
                foreach (var pair in handles.Where(p => WindowsContainmentNative.WaitForSingleObject(p.Value, 0) != 0))
                {
                    WindowsContainmentNative.TerminateObservedInertProcess(pair.Value, package.ExecutablePath, pair.Key.CreationTime);
                    forcedCleanup++;
                }
                foreach (var handle in handles.Values) WindowsContainmentNative.WaitForSingleObject(handle, 3000);
            }
            ContainmentOwnerResult? result = null;
            string resultPath = Path.Combine(ownerDirectory, "result.json");
            if (File.Exists(resultPath)) result = JsonSerializer.Deserialize<ContainmentOwnerResult>(File.ReadAllBytes(resultPath), ObservationJson);
            int peerCount = 0;
            string completePhase = Path.Combine(ownerDirectory, "before-native-permit.json");
            if (File.Exists(completePhase)) peerCount = ReadPhase(completePhase).Children.Length;
            bool expected = deathCase ? boundaryObserved && selectedPhase is not null && observedExited &&
                ParentDeathOracle.ConfirmsPostKill(selectedPhase, before, after, killAt, killReturnedAt, Stopwatch.Frequency,
                    killed, latchBefore, latchAfter, forcedCleanup != 0) :
                ContainmentCaseOracle.Expected(fault, result, observedExited, forcedCleanup != 0, peerCount,
                    File.Exists(Path.Combine(ownerDirectory, "incompatible-host-job-ready.json")));
            string disposition = fault is ContainmentCase.ParentDeathDuringCreation or ContainmentCase.ParentDeathAfterCreation ? "INDETERMINATE_KERNEL_BOUNDARY" :
                expected ? "PASS_OBSERVED_SCOPE_ONLY" : "FAIL_OR_INCOMPLETE_OBSERVATION";
            Write(output, "observation", new { Case = fault.ToString(), Source = args[3], ManifestSha256 = args[2], Disposition = disposition,
                WindowsBuild = Environment.OSVersion.VersionString, Owner = ownerIdentity, SelectedCheckpoint = selectedPhase,
                BeforeOwnerKill = before, AfterOwnerKill = after, OwnerKillInjected = killed, KillRequestTimestamp = killAt, KillCallReturnedTimestamp = killReturnedAt, TerminationLatchBefore = latchBefore,
                TerminationLatchAfter = latchAfter, BoundaryObserved = boundaryObserved, RetainedProcessesExited = observedExited,
                JobHandleHeldByObserver = false, ForcedOwnedProcessCleanup = forcedCleanup, OwnerResult = result,
                Milliseconds = elapsed.ElapsedMilliseconds, NativeAudioQualified = false });
            return disposition == "PASS_OBSERVED_SCOPE_ONLY" ? 0 : 4;
        }
        finally
        {
            if (!owner.HasExited) { owner.Kill(false); await owner.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
            foreach (var handle in handles.Values) handle.Dispose();
        }
    }

    private static void Write(string directory, string name, object value)
    {
        string temporary = Path.Combine(directory, name + ".partial");
        using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) JsonSerializer.Serialize(file, value, ObservationJson);
        File.Move(temporary, Path.Combine(directory, name + ".json"), false);
    }
}
