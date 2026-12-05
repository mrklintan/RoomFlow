using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace RoomFlow.WindowsAudio;

// Construct only from the original handle returned by the session's launcher
// (or an explicitly inherited/duplicated copy), never from OpenProcess(PID).
// The duplicate drops termination/write access and remains valid across PID reuse.
public sealed class RetainedProcessLifetime : IGuardianLifetime, IDisposable
{
    private readonly ProcessWaitHandle _wait;
    private readonly RegisteredWaitHandle _registration;
    private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _disposed;
    public uint ProcessId { get; }
    public long CreationFileTime { get; }
    public Task Ended => _ended.Task;

    public RetainedProcessLifetime(SafeProcessHandle original)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (original.IsInvalid || original.IsClosed) throw new ArgumentException("A retained process handle is required.", nameof(original));
        nint current = GetCurrentProcess();
        if (!DuplicateHandle(current, original, current, out var duplicate, 0x00101000, false, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        _wait = new ProcessWaitHandle(duplicate);
        try
        {
            ProcessId = GetProcessId(_wait.SafeWaitHandle);
            if (ProcessId == 0 || !GetProcessTimes(_wait.SafeWaitHandle, out long birth, out _, out _, out _))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            CreationFileTime = birth;
            _registration = ThreadPool.RegisterWaitForSingleObject(_wait,
                (_, timedOut) => { if (!timedOut) _ended.TrySetResult(); }, null, Timeout.Infinite, true);
        }
        catch { _wait.Dispose(); throw; }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _registration.Unregister(null);
        _wait.Dispose();
        // Disposing observation is unsafe for the guardian, never evidence that
        // the process exited. A fault also triggers fail-closed restoration.
        _ended.TrySetException(new ObjectDisposedException(nameof(RetainedProcessLifetime)));
    }

    private sealed class ProcessWaitHandle : WaitHandle
    {
        public ProcessWaitHandle(SafeWaitHandle handle) => SafeWaitHandle = handle;
    }

    [DllImport("kernel32.dll")] private static extern nint GetCurrentProcess();
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DuplicateHandle(nint sourceProcess, SafeProcessHandle source, nint targetProcess,
        out SafeWaitHandle target, uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint options);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint GetProcessId(SafeWaitHandle process);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(SafeWaitHandle process, out long creation, out long exit, out long kernel, out long user);
}
