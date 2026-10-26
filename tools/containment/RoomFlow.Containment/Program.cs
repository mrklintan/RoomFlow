using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using RoomFlow.AirPlay.Containment;
using RoomFlow.AirPlay.Helper;

[assembly: SupportedOSPlatform("windows")]

namespace RoomFlow.Containment;

internal static class Program
{
    private const string ExecutionFlag = "--execute-reviewed-inert-package";
    public static async Task<int> Main(string[] args)
    {
        try
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) || IntPtr.Size != 8) return 2;
            if (args is ["--leaf"]) { Thread.Sleep(10000); return 0; }
            if (args.Length == 6 && args[0] == "--helper") return await HelperAsync(args);
            if (args.Length == 7 && args[6] == ExecutionFlag)
            {
                if (args[0] == "--owner") return await OwnerAsync(args);
                if (args[0] == "--observe") return await ObserveAsync(args);
            }
            Console.WriteLine("This inert qualification package requires an exact reviewed manifest/source and separate execution assignment.");
            return 2;
        }
        catch (Exception) { Console.WriteLine("Containment package rejected or failed. No native/audio permission is implied."); return 2; }
    }

    private static async Task<int> HelperAsync(string[] args)
    {
        string pipeName = args[1];
        if (!pipeName.StartsWith("RoomFlow-P03-", StringComparison.Ordinal) || pipeName.Length != 45) return 2;
        var fault = ContainmentArguments.ParseCase(args[4]);
        using var parent = new SafeFileHandle(new nint(long.Parse(args[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture)), true);
        uint parentPid = uint.Parse(args[3], CultureInfo.InvariantCulture);
        if (parent.IsInvalid || WindowsContainmentNative.GetProcessId(parent) != parentPid ||
            WindowsContainmentNative.WaitForSingleObject(parent, 0) != 258 ||
            !string.Equals(Environment.ProcessPath, Path.GetFullPath(args[5]), StringComparison.OrdinalIgnoreCase)) return 2;
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        await pipe.ConnectAsync(5000, limit.Token);
        if (!WindowsContainmentNative.GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint serverPid) || serverPid != parentPid ||
            WindowsContainmentNative.WaitForSingleObject(parent, 0) != 258) return 2;
        var hello = HelperControlPacket.Decode(await ControlFrame.ReadAsync(pipe, limit.Token));
        if (hello.ProcessId != Environment.ProcessId || hello.RequestId != 1 || hello.Kind != HelperControlKind.Hello) return 2;
        var response = fault switch
        {
            ContainmentCase.WrongNonce => hello with { SessionId = Guid.NewGuid() },
            ContainmentCase.WrongRequest => hello with { RequestId = 5 },
            ContainmentCase.WrongPid => hello with { ProcessId = hello.ProcessId + 1 },
            _ => hello
        };
        if (fault == ContainmentCase.MalformedControl)
        {
            await pipe.WriteAsync(new byte[] { 1, 0, 0, 0, 0xff }, limit.Token); await pipe.FlushAsync(limit.Token);
            await Task.Delay(Timeout.InfiniteTimeSpan, limit.Token); return 2;
        }
        await ControlFrame.WriteAsync(pipe, response.Encode(), limit.Token);
        var inspect = HelperControlPacket.Decode(await ControlFrame.ReadAsync(pipe, limit.Token));
        if (inspect.SessionId != hello.SessionId || inspect.RequestId != 2 || inspect.ProcessId != Environment.ProcessId || inspect.Kind != HelperControlKind.Inspect) return 2;
        if (fault == ContainmentCase.ChildCrash) return 17;
        if (fault is ContainmentCase.Deadline or ContainmentCase.Cancellation)
        {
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

    private static async Task<int> OwnerAsync(string[] args)
    {
        var finished = new ManualResetEventSlim();
        var failSafe = new Thread(() =>
        {
            if (!finished.Wait(TimeSpan.FromSeconds(30))) WindowsContainmentNative.TerminateCurrentProcess(99);
        }) { IsBackground = true, Name = "Inert owner maximum lifetime" };
        failSafe.Start();
        try
        {
            var package = new PinnedContainmentPackage(args[1], args[2], args[3]);
            string output = package.RequireEvidenceDirectory(args[5]);
            var fault = ContainmentArguments.ParseCase(args[4]);
            if (fault == ContainmentCase.HashMismatch)
            {
                string wrong = (args[2][0] == '0' ? "1" : "0") + args[2][1..];
                try { using var invalid = new PinnedContainmentPackage(args[1], wrong, args[3]); }
                catch (InvalidDataException)
                { package.Dispose(); Write(output, "result", new ContainmentOwnerResult("PackageRejected", true, false, false, false, 0)); return 0; }
                package.Dispose(); return 2;
            }
            void Phase(string name, int[] children) => Write(output, name, new
            { Phase = name, OwnerPid = Environment.ProcessId, Children = children, Timestamp = Stopwatch.GetTimestamp(), NativePermit = false });
            using var incompatibleHost = fault == ContainmentCase.NestingFailure ? WindowsContainmentNative.ApplyIncompatibleHostJob() : null;
            if (incompatibleHost is not null) Phase("incompatible-host-job-ready", []);
            var owner = new WindowsContainmentOwner();
            var result = await owner.RunAsync(package, fault, output, Phase, CancellationToken.None);
            Write(output, "result", result);
            return result.Reaped ? 0 : 3;
        }
        finally { finished.Set(); failSafe.Join(1000); }
    }

    private static async Task<int> ObserveAsync(string[] args)
    {
        using var package = new PinnedContainmentPackage(args[1], args[2], args[3]);
        string output = package.RequireEvidenceDirectory(args[5]);
        using var executionLock = new FileStream(Path.Combine(package.Manifest.WorkspaceRoot, "artifacts", "containment-evidence", ".execution.lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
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
        var handles = new Dictionary<(uint Pid, long Created), SafeFileHandle>();
        bool killed = false, boundaryObserved = false;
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
        void Capture(uint parent, SafeFileHandle retainedParent)
        {
            long latest = WindowsContainmentNative.WaitForSingleObject(retainedParent, 0) == 0 ? WindowsContainmentNative.ExitTime(retainedParent) : long.MaxValue;
            foreach (var handle in WindowsContainmentNative.ObserveChildren(parent, package.ExecutablePath, ownerCreated, latest))
            {
                var key = (WindowsContainmentNative.GetProcessId(handle), WindowsContainmentNative.CreationTime(handle));
                if (!handles.TryAdd(key, handle)) handle.Dispose();
            }
        }
        try
        {
            while (!owner.HasExited && elapsed.Elapsed < TimeSpan.FromSeconds(35))
            {
                Capture((uint)owner.Id, ownerHandle);
                foreach (var key in handles.Keys.ToArray()) Capture(key.Pid, handles[key]);
                if (deathCase && !killed && File.Exists(Path.Combine(ownerDirectory, targetPhase + ".json")))
                {
                    int required = fault == ContainmentCase.ParentDeathBeforeNativePermit ? 2 : 1;
                    using var phase = JsonDocument.Parse(File.ReadAllText(Path.Combine(ownerDirectory, targetPhase + ".json")));
                    long tick = phase.RootElement.GetProperty("Timestamp").GetInt64();
                    boundaryObserved = handles.Count >= required && Stopwatch.GetElapsedTime(tick) <= TimeSpan.FromMilliseconds(500);
                    owner.Kill(false); // Only the retained owner Process created by this observer.
                    killed = true;
                }
                await Task.Delay(2);
            }
            if (!owner.HasExited) { owner.Kill(false); killed = true; }
            await owner.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Capture((uint)owner.Id, ownerHandle);
            foreach (var key in handles.Keys.ToArray()) Capture(key.Pid, handles[key]);
            var reap = Stopwatch.StartNew();
            while (handles.Values.Any(h => WindowsContainmentNative.WaitForSingleObject(h, 0) != 0) && reap.Elapsed < TimeSpan.FromSeconds(3))
                await Task.Delay(10);
            bool observedExited = handles.Values.All(h => WindowsContainmentNative.WaitForSingleObject(h, 0) == 0);
            int forcedCleanup = 0;
            if (!observedExited)
            {
                foreach (var pair in handles.Where(p => WindowsContainmentNative.WaitForSingleObject(p.Value, 0) != 0))
                {
                    WindowsContainmentNative.TerminateObservedInertProcess(pair.Value, package.ExecutablePath, pair.Key.Created);
                    forcedCleanup++;
                }
                foreach (var handle in handles.Values) WindowsContainmentNative.WaitForSingleObject(handle, 3000);
            }
            ContainmentOwnerResult? result = null;
            string resultPath = Path.Combine(ownerDirectory, "result.json");
            if (File.Exists(resultPath)) result = JsonSerializer.Deserialize<ContainmentOwnerResult>(File.ReadAllText(resultPath));
            bool expected = deathCase ? killed && boundaryObserved && observedExited : Expected(fault, result, ownerDirectory) && observedExited;
            // A pre-call marker/raced termination does not establish the kernel's in-flight boundary.
            string disposition = fault is ContainmentCase.ParentDeathDuringCreation or ContainmentCase.ParentDeathAfterCreation ? "INDETERMINATE_KERNEL_BOUNDARY" :
                expected ? "PASS_OBSERVED_SCOPE_ONLY" : "FAIL_OR_INCOMPLETE_OBSERVATION";
            Write(output, "observation", new { Case = fault.ToString(), Source = args[3], ManifestSha256 = args[2], Disposition = disposition,
                OwnerPid = owner.Id, OwnerCreationTime = ownerCreated, RetainedProcessCount = handles.Count,
                BoundaryObserved = boundaryObserved, RetainedProcessesExited = observedExited, JobHandleHeldByObserver = false,
                ForcedOwnedProcessCleanup = forcedCleanup, Owner = result, Milliseconds = elapsed.ElapsedMilliseconds, NativeAudioQualified = false });
            return disposition == "PASS_OBSERVED_SCOPE_ONLY" ? 0 : 4;
        }
        finally
        {
            if (!owner.HasExited) { owner.Kill(false); await owner.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
            foreach (var handle in handles.Values) handle.Dispose();
        }
    }

    private static bool Expected(ContainmentCase fault, ContainmentOwnerResult? result, string ownerDirectory)
    {
        if (result is null || !result.Reaped || result.KillError != 0) return false;
        bool inspected = result.Outcome == "Inspected";
        return fault switch
        {
            ContainmentCase.Inspection => inspected,
            ContainmentCase.NoParallel => inspected && result.ParallelReservationRejected,
            ContainmentCase.Deadline => result.DeadlineExpired && result.WorkMilliseconds is >= 19500 and <= 20500 &&
                result.ReapMilliseconds <= 3000 && File.Exists(Path.Combine(ownerDirectory, "inspection-request.json")),
            ContainmentCase.Cancellation => !result.DeadlineExpired && result.Outcome == "Cancelled" && File.Exists(Path.Combine(ownerDirectory, "inspection-request.json")),
            ContainmentCase.CleanupTimeout => result.Outcome == "ExplicitReapRetry" && result.QuarantineObserved && result.ParallelReservationRejected,
            ContainmentCase.HashMismatch => result.Outcome == "PackageRejected" && !File.Exists(Path.Combine(ownerDirectory, "after-creation.json")),
            ContainmentCase.NestingFailure => result.Outcome == "InitializationRejected" && result.Stage == "CreateProcess" && result.NativeError != 0 &&
                File.Exists(Path.Combine(ownerDirectory, "incompatible-host-job-ready.json")) && !File.Exists(Path.Combine(ownerDirectory, "after-creation.json")),
            ContainmentCase.AttributeFailure => result.Outcome == "InitializationRejected" && result.Stage == "Attributes" && result.NativeError != 0,
            ContainmentCase.InheritanceFailure => result.Outcome == "InitializationRejected" && result.Stage == "Attributes" && result.NativeError == 0,
            ContainmentCase.CreateFailure or ContainmentCase.ContainmentFailure => result.Outcome == "InitializationRejected" && result.Stage == "CreateProcess" && result.NativeError != 0,
            ContainmentCase.AclMismatch => !File.Exists(Path.Combine(ownerDirectory, "inspection-request.json")) &&
                ((result.Outcome == "InitializationRejected" && result.Stage == "PipeAcl" && result.NativeError == 5) ||
                 (result.Stage == "PipePeer" && result.DeadlineExpired)),
            ContainmentCase.PeerPidMismatch or ContainmentCase.PeerSessionMismatch or ContainmentCase.WrongNonce or
                ContainmentCase.WrongRequest or ContainmentCase.WrongPid or ContainmentCase.MalformedControl => result.Outcome == "ProtocolRejected",
            ContainmentCase.ChildCrash => result.Outcome == "Failed",
            ContainmentCase.Descendant => inspected && JsonDocument.Parse(File.ReadAllText(Path.Combine(ownerDirectory, "before-native-permit.json")))
                .RootElement.GetProperty("Children").GetArrayLength() == 2,
            _ => false
        };
    }

    private static void Write(string directory, string name, object value)
    {
        string temporary = Path.Combine(directory, name + ".partial");
        using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) JsonSerializer.Serialize(file, value);
        File.Move(temporary, Path.Combine(directory, name + ".json"), false);
    }
}
