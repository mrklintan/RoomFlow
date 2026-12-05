using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace RoomFlow.AirPlay.Runtime;

// The caller constructs and retains this owner BEFORE Start. A failure after
// CreateProcess cannot hide the original returned process/thread/job handles.
[SupportedOSPlatform("windows")]
public sealed class OwnedNativeProcess(string executable, string executableSha256, bool engine,
    string? guardianPipe = null, SafeProcessHandle? observedEngine = null) : IAsyncDisposable
{
    private readonly SemaphoreSlim _serial = new(1);
    private readonly object _creationGate = new();
    private readonly TaskCompletionSource _startFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _stopRequested;
    private SafeFileHandle? _job, _thread;
    private SafeProcessHandle? _process;
    private FileStream? _input, _output;
    private bool _startAttempted, _released;
    private bool _guardianMayOwnRouting;
    private uint? _exitCode;
    public SafeProcessHandle OriginalHandle => _process ?? throw new InvalidOperationException("The process has not been created.");
    public uint ProcessId { get; private set; }
    public long CreationFileTime { get; private set; }
    public Stream Input => _input ?? throw new InvalidOperationException("This process has no input pipe.");
    public Stream Output => _output ?? throw new InvalidOperationException("This process has no output pipe.");
    public bool Created => _process is not null;
    public bool CreationPending { get { lock (_creationGate) return _startAttempted && !_startFinished.Task.IsCompleted; } }

    public void Start()
    {
        lock (_creationGate)
        {
            if (_startAttempted || _stopRequested || _released) throw new InvalidOperationException("The process owner is single use.");
            _startAttempted = true;
        }
        try { StartCore(); }
        finally { _startFinished.TrySetResult(); }
    }
    private void StartCore()
    {
        if (!Path.IsPathFullyQualified(executable) || executable.StartsWith(@"\\", StringComparison.Ordinal) ||
            executableSha256.Length != 64 || !executableSha256.All(Uri.IsHexDigit) ||
            engine && Path.GetFileName(executable) != "roomflow-host.exe" ||
            !engine && (guardianPipe is null || observedEngine is null)) throw new InvalidDataException("Invalid owned process profile.");
        for (string? part = executable; part is not null; part = Path.GetDirectoryName(part))
            if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("The owned executable cannot use a reparse point.");
        using var image = new FileStream(executable, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (Convert.ToHexString(SHA256.HashData(image)) != executableSha256.ToUpperInvariant()) throw new InvalidDataException("The owned executable changed.");
        using var parent = DuplicateCurrent();
        using var engineCopy = observedEngine is null ? null : DuplicateInherited(observedEngine);
        SafeFileHandle? childInput = null, childOutput = null, parentInput = null, parentOutput = null;
        nint attributes = 0, handleList = 0, jobList = 0, environment = 0;
        bool initialized = false;
        try
        {
            List<nint> inherited = [parent.DangerousGetHandle()];
            if (engine)
            {
                var security = new SecurityAttributes { Size = (uint)Marshal.SizeOf<SecurityAttributes>(), Inherit = true };
                Check(CreatePipe(out childInput, out parentInput, ref security, 4096));
                Check(CreatePipe(out parentOutput, out childOutput, ref security, 4096));
                Check(SetHandleInformation(parentInput, 1, 0)); Check(SetHandleInformation(parentOutput, 1, 0));
                inherited.Add(childInput.DangerousGetHandle()); inherited.Add(childOutput.DangerousGetHandle());
                _input = new FileStream(parentInput, FileAccess.Write, 4096, false); parentInput = null;
                _output = new FileStream(parentOutput, FileAccess.Read, 4096, false); parentOutput = null;
            }
            else inherited.Add(engineCopy!.DangerousGetHandle());
            // Both profiles start atomically contained. The guardian bootstrap
            // cannot outlive a conductor that dies before its first instruction.
            _job = CreateJobObjectW(0, null); Valid(_job);
            var limits = ProcessLimits(killOnClose: true);
            Check(SetInformationJobObject(_job, 9, ref limits, (uint)Marshal.SizeOf<ExtendedLimits>()));
            Check(GetHandleInformation(_job, out uint flags));
            if ((flags & 1) != 0) throw new InvalidDataException("The owned process job must not be inherited.");
            nuint bytes = 0; InitializeProcThreadAttributeList(0, 2, 0, ref bytes);
            if (bytes is 0 or > 65536) throw new InvalidDataException("Invalid process attribute capacity.");
            attributes = Marshal.AllocHGlobal((int)bytes);
            Check(InitializeProcThreadAttributeList(attributes, 2, 0, ref bytes)); initialized = true;
            handleList = Marshal.AllocHGlobal(inherited.Count * IntPtr.Size);
            for (int i = 0; i < inherited.Count; i++) Marshal.WriteIntPtr(handleList, i * IntPtr.Size, inherited[i]);
            Check(UpdateProcThreadAttribute(attributes, 0, 0x20002, handleList, (nuint)(inherited.Count * IntPtr.Size), 0, 0));
            jobList = Marshal.AllocHGlobal(IntPtr.Size); Marshal.WriteIntPtr(jobList, _job!.DangerousGetHandle());
            Check(UpdateProcThreadAttribute(attributes, 0, 0x2000d, jobList, (nuint)IntPtr.Size, 0, 0));
            var startup = new StartupInfoEx { Startup = new StartupInfo { Size = (uint)Marshal.SizeOf<StartupInfoEx>(),
                Flags = engine ? 0x101u : 1u, StdIn = childInput?.DangerousGetHandle() ?? 0, StdOut = childOutput?.DangerousGetHandle() ?? 0 }, Attributes = attributes };
            string parentHex = parent.DangerousGetHandle().ToInt64().ToString("X", CultureInfo.InvariantCulture);
            string[] args = engine ? [executable, "--roomflow-host-v1", parentHex, Environment.ProcessId.ToString(CultureInfo.InvariantCulture), Birth(parent).ToString(CultureInfo.InvariantCulture)]
                : [executable, "--routing-guardian-v1", guardianPipe!, parentHex, engineCopy!.DangerousGetHandle().ToInt64().ToString("X", CultureInfo.InvariantCulture)];
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            environment = Marshal.StringToHGlobalUni("SystemRoot=" + windows + "\0windir=" + windows + "\0\0");
            ThrowIfStopped();
            bool success = CreateProcessW(executable, new StringBuilder(string.Join(' ', args.Select(Quote))), 0, 0, true,
                0x08000000 | 0x80000 | 0x400 | 4, environment, Path.GetDirectoryName(executable)!, ref startup, out var returned);
            if (!success) throw new Win32Exception(Marshal.GetLastWin32Error()); // Failed PI is never consumed.
            _process = new SafeProcessHandle(returned.Process, true); _thread = new SafeFileHandle(returned.Thread, true);
            ThrowIfStopped();
            ProcessId = returned.ProcessId; CreationFileTime = Birth(_process);
            var path = new StringBuilder(32768); uint pathSize = 32768;
            Check(QueryFullProcessImageNameW(_process, 0, path, ref pathSize));
            if (GetProcessId(_process) != ProcessId || !StringComparer.OrdinalIgnoreCase.Equals(path.ToString(), executable)) throw new InvalidDataException("Returned owned process identity mismatch.");
            {
                Check(IsProcessInJob(_process, _job!, out bool member)); if (!member) throw new InvalidDataException("The owned process was not created in its job.");
                Check(QueryInformationJobObject(_job!, 1, out var accounting, (uint)Marshal.SizeOf<Accounting>(), out _));
                if (accounting.TotalProcesses != 1 || accounting.ActiveProcesses != 1) throw new InvalidDataException("The owned process inventory is not exactly one.");
            }
            lock (_creationGate)
            {
                if (_stopRequested) throw new OperationCanceledException("Owned process resume was stopped.");
                if (ResumeThread(_thread) != 1) throw new Win32Exception(Marshal.GetLastWin32Error());
                _thread.Dispose(); _thread = null;
            }
        }
        finally
        {
            childInput?.Dispose(); childOutput?.Dispose(); parentInput?.Dispose(); parentOutput?.Dispose();
            if (initialized) DeleteProcThreadAttributeList(attributes);
            if (attributes != 0) Marshal.FreeHGlobal(attributes); if (handleList != 0) Marshal.FreeHGlobal(handleList);
            if (jobList != 0) Marshal.FreeHGlobal(jobList); if (environment != 0) Marshal.FreeHGlobal(environment);
        }
    }

    public bool HasExited => _exitCode.HasValue || _process is not null && !_process.IsClosed && WaitForSingleObject(_process, 0) == 0;
    public uint ExitCode
    {
        get { if (_exitCode.HasValue) return _exitCode.Value; if (!HasExited) throw new InvalidOperationException("The original process is not signalled."); Check(GetExitCodeProcess(_process!, out uint code)); return code; }
    }
    public void MarkRoutingOwnershipPossible()
    {
        lock (_creationGate)
        {
            if (engine || _stopRequested || _released || !_startFinished.Task.IsCompleted || _process is null || HasExited || _job is null)
                throw new InvalidOperationException("Only a live authenticated routing guardian can acquire routing ownership.");
            // Before Prepare is sent, move from kernel bootstrap cleanup to the
            // helper's retained-UI/engine/channel lifetime and restore protocol.
            // Mark conservatively BEFORE changing the job; a failed disarm must
            // never enable an unconditional later termination of a possible owner.
            _guardianMayOwnRouting = true;
            var limits = ProcessLimits(killOnClose: false);
            Check(SetInformationJobObject(_job, 9, ref limits, (uint)Marshal.SizeOf<ExtendedLimits>()));
        }
    }
    private static ExtendedLimits ProcessLimits(bool killOnClose) => new()
    {
        Basic = new BasicLimits { Flags = (killOnClose ? 0x2000u : 0u) | 8 | 0x200, ActiveProcesses = 1 },
        JobMemory = 512u * 1024 * 1024
    };
    public async Task StopAsync(TimeSpan? gracefulExit=null)
    {
        await _serial.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_released) return;
            bool starting;
            lock (_creationGate) { _stopRequested = true; starting = _startAttempted; }
            if (starting && !_startFinished.Task.IsCompleted)
            {
                try { await _startFinished.Task.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
                catch (TimeoutException)
                {
                    // Creation is still in flight. A future returned child stays
                    // suspended because Stop blocks the resume permit. Retain all
                    // owners until creation returns; never claim clean completion.
                    if ((engine || !_guardianMayOwnRouting) && _job is not null && !_job.IsClosed) Check(TerminateJobObject(_job, 0x52463031));
                    throw new IOException("Owned process creation has not returned; cleanup remains pending.");
                }
            }
            FileStream? input = _input;
            if (input is not null)
            {
                Task closeInput = Task.Run(input.Dispose);
                try { await closeInput.WaitAsync(TimeSpan.FromMilliseconds(250)).ConfigureAwait(false); }
                catch (TimeoutException)
                {
                    if (engine && _job is not null) Check(TerminateJobObject(_job, 0x52463031));
                    await closeInput.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
                }
                _input = null;
            }
            if (_process is not null)
            {
                bool exited = await WaitAsync(engine?gracefulExit??TimeSpan.FromSeconds(2):TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                if (!exited && engine)
                {
                    // Only our original Job, never a PID/name lookup. Implicit
                    // last-close cleanup has no invented child exit-code oracle.
                    Check(TerminateJobObject(_job!, 0x52463031));
                    exited = await WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
                }
                else if (!exited && !_guardianMayOwnRouting)
                {
                    // No Prepare command has been submitted: this helper cannot
                    // yet own persistent routing. Retain/reap the original only.
                    Check(TerminateJobObject(_job!, 0x52463032));
                    exited = await WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
                }
                if (!exited) throw new IOException("Owned process cleanup is incomplete; retained ownership must remain available.");
                Check(GetExitCodeProcess(_process, out uint code)); _exitCode = code;
            }
            _output?.Dispose(); _output = null; _thread?.Dispose(); _thread = null;
            _process?.Dispose(); _job?.Dispose(); _job = null; _released = true;
        }
        finally { _serial.Release(); }
    }
    private Task<bool> WaitAsync(TimeSpan timeout) => Task.Run(() =>
    {
        long start = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(start) < timeout)
        {
            uint result = WaitForSingleObject(_process!, 50);
            if (result == 0) return true;
            if (result != 258) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        return false;
    });
    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);
    private void ThrowIfStopped() { lock (_creationGate) { if (_stopRequested) throw new OperationCanceledException("Owned process startup was stopped before resume."); } }
    private static SafeProcessHandle DuplicateCurrent()
    {
        nint current = GetCurrentProcess(); Check(DuplicateHandle(current, current, current, out var result, 0x00101000, true, 0)); return result;
    }
    private static SafeProcessHandle DuplicateInherited(SafeProcessHandle original)
    {
        nint current = GetCurrentProcess(); Check(DuplicateProcessHandle(current, original, current, out var result, 0x00101000, true, 0)); return result;
    }
    private static long Birth(SafeProcessHandle process) { Check(GetProcessTimes(process, out long birth, out _, out _, out _)); return birth; }
    private static void Valid(SafeHandle handle) { if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error()); }
    private static void Check(bool success) { if (!success) throw new Win32Exception(Marshal.GetLastWin32Error()); }
    private static string Quote(string value)
    {
        var result = new StringBuilder("\""); int slashes = 0;
        foreach (char c in value) { if (c == '\\') { slashes++; continue; } if (c == '"') { result.Append('\\', slashes * 2 + 1).Append(c); slashes = 0; continue; } result.Append('\\', slashes).Append(c); slashes = 0; }
        return result.Append('\\', slashes * 2).Append('"').ToString();
    }

    [StructLayout(LayoutKind.Sequential)] private struct SecurityAttributes { public uint Size; public nint Descriptor; [MarshalAs(UnmanagedType.Bool)] public bool Inherit; }
    [StructLayout(LayoutKind.Sequential)] private struct StartupInfo { public uint Size; public nint Reserved, Desktop, Title; public uint X,Y,XSize,YSize,XCount,YCount,Fill,Flags; public ushort ShowWindow,ReservedSize; public nint ReservedBytes,StdIn,StdOut,StdError; }
    [StructLayout(LayoutKind.Sequential)] private struct StartupInfoEx { public StartupInfo Startup; public nint Attributes; }
    [StructLayout(LayoutKind.Sequential)] private struct ProcessInformation { public nint Process,Thread; public uint ProcessId,ThreadId; }
    [StructLayout(LayoutKind.Sequential)] private struct BasicLimits { public long ProcessTime,JobTime; public uint Flags; public nuint MinWorkingSet,MaxWorkingSet; public uint ActiveProcesses; public nuint Affinity; public uint Priority,Scheduling; }
    [StructLayout(LayoutKind.Sequential)] private struct IoCounters { public ulong ReadOps,WriteOps,OtherOps,ReadBytes,WriteBytes,OtherBytes; }
    [StructLayout(LayoutKind.Sequential)] private struct ExtendedLimits { public BasicLimits Basic; public IoCounters Io; public nuint ProcessMemory,JobMemory,PeakProcessMemory,PeakJobMemory; }
    [StructLayout(LayoutKind.Sequential)] private struct Accounting { public long UserTime,KernelTime,ThisUserTime,ThisKernelTime; public uint PageFaults,TotalProcesses,ActiveProcesses,TerminatedProcesses; }
    [DllImport("kernel32.dll")] private static extern nint GetCurrentProcess();
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool DuplicateHandle(nint sourceProcess,nint source,nint targetProcess,out SafeProcessHandle target,uint access,[MarshalAs(UnmanagedType.Bool)]bool inherit,uint options);
    [DllImport("kernel32.dll",EntryPoint="DuplicateHandle",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool DuplicateProcessHandle(nint sourceProcess,SafeProcessHandle source,nint targetProcess,out SafeProcessHandle target,uint access,[MarshalAs(UnmanagedType.Bool)]bool inherit,uint options);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool CreatePipe(out SafeFileHandle read,out SafeFileHandle write,ref SecurityAttributes attributes,uint size);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool SetHandleInformation(SafeFileHandle handle,uint mask,uint flags);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool GetHandleInformation(SafeFileHandle handle,out uint flags);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] private static extern SafeFileHandle CreateJobObjectW(nint attributes,string? name);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool SetInformationJobObject(SafeFileHandle job,int information,ref ExtendedLimits value,uint bytes);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool QueryInformationJobObject(SafeFileHandle job,int information,out Accounting value,uint bytes,out uint returned);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool IsProcessInJob(SafeProcessHandle process,SafeFileHandle job,[MarshalAs(UnmanagedType.Bool)]out bool member);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool TerminateJobObject(SafeFileHandle job,uint exitCode);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool InitializeProcThreadAttributeList(nint attributes,int count,uint flags,ref nuint bytes);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool UpdateProcThreadAttribute(nint attributes,uint flags,nuint attribute,nint value,nuint bytes,nint previous,nint returned);
    [DllImport("kernel32.dll")] private static extern void DeleteProcThreadAttributeList(nint attributes);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool CreateProcessW(string application,StringBuilder command,nint processSecurity,nint threadSecurity,[MarshalAs(UnmanagedType.Bool)]bool inherit,uint flags,nint environment,string directory,ref StartupInfoEx startup,out ProcessInformation result);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern uint ResumeThread(SafeFileHandle thread);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern uint GetProcessId(SafeProcessHandle process);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool GetProcessTimes(SafeProcessHandle process,out long birth,out long exit,out long kernel,out long user);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern uint WaitForSingleObject(SafeProcessHandle process,uint milliseconds);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool GetExitCodeProcess(SafeProcessHandle process,out uint code);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool TerminateProcess(SafeProcessHandle process,uint code);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process,uint flags,StringBuilder path,ref uint size);
}
