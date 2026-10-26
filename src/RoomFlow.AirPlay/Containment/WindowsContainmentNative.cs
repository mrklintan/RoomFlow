using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace RoomFlow.AirPlay.Containment;

[SupportedOSPlatform("windows")]
public static class WindowsContainmentNative
{
    public const uint DetachedProcess = 8; // Console association only; not a Job breakaway flag.
    public const uint Suspended = 4, ExtendedStartup = 0x80000, UnicodeEnvironment = 0x400, NoWindow = 0x08000000;
    public const uint QueryAndSynchronize = 0x00101000;
    internal const uint JobFlags = 0x2000 | 0x8 | 0x200; // kill-on-close, two active processes, Job memory.
    internal const nuint JobList = 0x0002000d, HandleList = 0x00020002;

    [StructLayout(LayoutKind.Sequential)]
    internal struct SecurityAttributes { public uint Length; public nint Descriptor; [MarshalAs(UnmanagedType.Bool)] public bool Inherit; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct StartupInfo
    {
        public uint Size; public nint Reserved, Desktop, Title;
        public uint X, Y, XSize, YSize, XCount, YCount, Fill, Flags;
        public ushort ShowWindow, ReservedSize; public nint ReservedBytes, StdIn, StdOut, StdError;
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct StartupInfoEx { public StartupInfo Startup; public nint Attributes; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct ProcessInformation { public nint Process, Thread; public uint ProcessId, ThreadId; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct BasicLimits
    {
        public long ProcessTime, JobTime; public uint Flags; public nuint MinWorkingSet, MaxWorkingSet;
        public uint ActiveProcesses; public nuint Affinity; public uint Priority, Scheduling;
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct IoCounters { public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct ExtendedLimits
    {
        public BasicLimits Basic; public IoCounters Io;
        public nuint ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct ProcessEntry
    {
        public uint Size, Usage, ProcessId; public nuint Heap;
        public uint Module, Threads, ParentId; public int Priority; public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string File;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern SafeFileHandle CreateJobObjectW(nint attributes, string? name);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetInformationJobObject(SafeFileHandle job, int infoClass, ref ExtendedLimits limits, uint size);
    [DllImport("kernel32.dll", EntryPoint = "SetInformationJobObject", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetJobUiRestrictions(SafeFileHandle job, int infoClass, ref uint limits, uint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeFileHandle process);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool QueryInformationJobObject(SafeFileHandle job, int infoClass, nint buffer, uint size, out uint returned);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool TerminateJobObject(SafeFileHandle job, uint code);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsProcessInJob(SafeFileHandle process, SafeFileHandle job, [MarshalAs(UnmanagedType.Bool)] out bool inside);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool InitializeProcThreadAttributeList(nint list, int count, uint flags, ref nuint bytes);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool UpdateProcThreadAttribute(nint list, uint flags, nuint attribute, nint value, nuint size, nint previous, nint returned);
    [DllImport("kernel32.dll")]
    internal static extern void DeleteProcThreadAttributeList(nint list);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool CreateProcessW(string application, StringBuilder command, nint processAttributes,
        nint threadAttributes, [MarshalAs(UnmanagedType.Bool)] bool inheritHandles, uint flags,
        nint environment, string currentDirectory, ref StartupInfoEx startup, out ProcessInformation process);
    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern uint ResumeThread(SafeFileHandle thread);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetHandleInformation(SafeFileHandle handle, out uint flags);
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern SafeFileHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern uint GetProcessId(SafeFileHandle process);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool ProcessIdToSessionId(uint processId, out uint sessionId);
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern uint WaitForSingleObject(SafeFileHandle handle, uint milliseconds);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool QueryFullProcessImageNameW(SafeFileHandle process, uint flags, StringBuilder path, ref uint length);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetProcessTimes(SafeFileHandle process, out long created, out long exited, out long kernel, out long user);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetExitCodeProcess(SafeFileHandle process, out uint code);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern SafePipeHandle CreateNamedPipeW(string name, uint openMode, uint pipeMode, uint maxInstances,
        uint outputSize, uint inputSize, uint timeout, ref SecurityAttributes attributes);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string sddl, uint revision, out nint descriptor, out uint size);
    [DllImport("kernel32.dll")]
    internal static extern nint LocalFree(nint memory);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint processId);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);
    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint processId);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool Process32FirstW(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool Process32NextW(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", EntryPoint = "TerminateProcess", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateSelf(nint process, uint code);
    [DllImport("kernel32.dll", EntryPoint = "TerminateProcess", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateObserved(SafeFileHandle process, uint code);

    // Only called with the original process handle retained from THIS successful suspended CreateProcess return.
    // No PID lookup, new handle/access request, assignment fallback or helper execution.
    internal static bool TerminateReturnedSuspendedProcess(SafeFileHandle returnedProcess, out int error)
    {
        bool result = TerminateObserved(returnedProcess, 0x504f33);
        error = result ? 0 : Marshal.GetLastWin32Error(); return result;
    }

    public static void TerminateCurrentProcess(uint code) => Check(TerminateSelf(-1, code));

    // Negative test setup ONLY: associate this disposable OWNER, never the helper,
    // with a UI-limited host Job. Helper creation still uses JOB_LIST, never assignment fallback.
    public static SafeFileHandle ApplyIncompatibleHostJob()
    {
        var job = CreateJobObjectW(0, null);
        try
        {
            Valid(job); uint uiLimits = 1;
            Check(SetJobUiRestrictions(job, 4, ref uiLimits, 4));
            using var self = OpenProcess(QueryAndSynchronize | 0x101, false, (uint)Environment.ProcessId); Valid(self);
            Check(AssignProcessToJobObject(job, self)); return job;
        }
        catch { job.Dispose(); throw; }
    }

    public static void TerminateObservedInertProcess(SafeFileHandle process, string expectedImage, long expectedCreation)
    {
        if (!string.Equals(ImagePath(process), expectedImage, StringComparison.OrdinalIgnoreCase) || CreationTime(process) != expectedCreation)
            throw new InvalidDataException("Cleanup process identity changed.");
        Check(TerminateObserved(process, 0x504f33));
    }

    internal static void Check(bool success) { if (!success) throw new Win32Exception(Marshal.GetLastWin32Error()); }
    internal static void Valid(SafeHandle handle) { if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error()); }

    public static JobAccountingQuery QueryAccounting(SafeFileHandle job)
    {
        const int bytes = 48;
        nint buffer = Marshal.AllocHGlobal(bytes);
        try
        {
            bool ok = QueryInformationJobObject(job, 1, buffer, bytes, out uint returned);
            int error = ok ? 0 : Marshal.GetLastWin32Error();
            if (!ok || returned < bytes) return new(false, 0, 0, 0, error);
            return new(true, unchecked((uint)Marshal.ReadInt32(buffer, 36)),
                unchecked((uint)Marshal.ReadInt32(buffer, 40)), unchecked((uint)Marshal.ReadInt32(buffer, 44)), 0);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    public static JobPidQuery QueryPidEvidence(SafeFileHandle job)
    {
        const int capacity = 4, bytes = 8 + capacity * 8;
        nint buffer = Marshal.AllocHGlobal(bytes);
        try
        {
            bool ok = QueryInformationJobObject(job, 3, buffer, bytes, out uint returned);
            int error = ok ? 0 : Marshal.GetLastWin32Error();
            if (!ok) return new(false, 0, 0, capacity, returned, [], error);
            uint assigned = unchecked((uint)Marshal.ReadInt32(buffer)), count = unchecked((uint)Marshal.ReadInt32(buffer, 4));
            if (assigned != count || count > capacity || returned < 8 + count * 8)
                return new(false, assigned, count, capacity, returned, [], error);
            var pids = Enumerable.Range(0, (int)count).Select(index => checked((int)Marshal.ReadInt64(buffer, 8 + index * 8))).ToArray();
            return new(true, assigned, count, capacity, returned, pids, 0);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    public static int? ParentPidOf(int target)
    {
        using var snapshot = CreateToolhelp32Snapshot(2, 0); Valid(snapshot);
        var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>(), File = "" };
        bool found = Process32FirstW(snapshot, ref entry);
        while (found)
        {
            if (entry.ProcessId == target) return checked((int)entry.ParentId);
            found = Process32NextW(snapshot, ref entry);
        }
        return null; // No lookup of an unrelated parent or a later PID incarnation.
    }

    internal static uint[] JobProcesses(SafeFileHandle job)
    {
        const int capacity = 4, bytes = 8 + capacity * 8;
        nint buffer = Marshal.AllocHGlobal(bytes);
        try
        {
            Check(QueryInformationJobObject(job, 3, buffer, bytes, out _));
            uint assigned = (uint)Marshal.ReadInt32(buffer), count = (uint)Marshal.ReadInt32(buffer, 4);
            if (assigned != count || count > capacity) throw new InvalidDataException("The bounded Job inventory is incomplete.");
            return Enumerable.Range(0, (int)count).Select(i => checked((uint)Marshal.ReadInt64(buffer, 8 + i * 8))).ToArray();
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    public static string ImagePath(SafeFileHandle process)
    {
        var path = new StringBuilder(32768); uint length = (uint)path.Capacity;
        Check(QueryFullProcessImageNameW(process, 0, path, ref length)); return path.ToString();
    }
    public static long CreationTime(SafeFileHandle process)
    { Check(GetProcessTimes(process, out long created, out _, out _, out _)); return created; }
    public static long ExitTime(SafeFileHandle process)
    { Check(GetProcessTimes(process, out _, out long exited, out _, out _)); return exited; }

    // Observation takes PROCESS handles only. Never duplicate/open the owner's Job.
    public static IReadOnlyList<SafeFileHandle> ObserveChildren(uint parentPid, string expectedImage, long earliestCreation, long latestCreation)
    {
        var result = new List<SafeFileHandle>();
        using var snapshot = CreateToolhelp32Snapshot(2, 0); Valid(snapshot);
        var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>(), File = "" };
        bool found = Process32FirstW(snapshot, ref entry);
        while (found)
        {
            if (entry.ParentId == parentPid)
            {
                var handle = OpenProcess(QueryAndSynchronize | 1, false, entry.ProcessId);
                try
                {
                    if (!handle.IsInvalid && string.Equals(ImagePath(handle), expectedImage, StringComparison.OrdinalIgnoreCase) &&
                        CreationTime(handle) >= earliestCreation && CreationTime(handle) <= latestCreation) { result.Add(handle); handle = null!; }
                }
                catch (Win32Exception) { }
                finally { handle?.Dispose(); }
            }
            found = Process32NextW(snapshot, ref entry);
        }
        return result;
    }
}
