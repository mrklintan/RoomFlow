using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32.SafeHandles;
using RoomFlow.AirPlay.Containment;
using RoomFlow.AirPlay.Helper;
using static RoomFlow.AirPlay.Containment.WindowsContainmentNative;

namespace RoomFlow.AirPlay.OfflineMf;

public sealed class OfflineMfCodecException(string stage, int? nativeHresult, int? shutdownHresult = null, int? cycleIndex = null) : IOException("Offline MF codec failed at " + stage)
{ public string Stage { get; } = stage; public int? NativeHresult { get; } = nativeHresult; public int? ShutdownHresult { get; } = shutdownHresult; public int? CycleIndex { get; } = cycleIndex; }

// Dormant: only the explicit standalone CLI calls this; the app has no reference/composition change.
[SupportedOSPlatform("windows")]
public sealed class OfflineMfSupervisor(HelperOwnershipGate ownership)
{
    public async Task RunAsync(OfflineMfPackage package, string output, ContainmentExecutionLock execution, CancellationToken caller)
    {
        execution.QuarantineBeforeCreation();
        var reservation = ownership.Reserve(); reservation.Attach();
        var lease = new Lease(package);
        try { await lease.RunAsync(output, caller).ConfigureAwait(false); }
        finally
        {
            bool confirmed = await lease.CleanupAsync().ConfigureAwait(false);
            bool executionReleased = false; Exception? executionError = null;
            if (confirmed)
            {
                reservation.ConfirmReaped();
                try { execution.ConfirmOwnedCleanup(); executionReleased = true; }
                catch (Exception error) { executionError = error; }
            } // Otherwise both quarantines survive, including across fresh CLI invocations.
            lease.Save(output, confirmed, executionReleased, executionError);
            if (executionError is not null) throw new IOException("Durable execution exclusion was not released.", executionError);
            if (!confirmed) throw new IOException("Offline MF cleanup was not confirmed; ownership retained.");
        }
        lease.EnsureSuccessfulCompletion();
    }

    private sealed class Lease(OfflineMfPackage package)
    {
        private SafeFileHandle? _job, _parent, _process, _thread;
        private NamedPipeServerStream? _control, _data;
        private readonly CancellationTokenSource _work = new();
        private readonly ManualResetEventSlim _shutdown = new();
        private Thread? _watchdog;
        private long _armed, _released, _resourcesReleased;
        private OfflineMfBudget? _budget;
        private int _jobKillAttempt, _returnedKillAttempt;
        private bool _created, _member, _completed;
        private OfflineMfBinding? _binding;
        private Task? _io, _completion;
        private Exception? _workError;
        private int _jobKillError, _returnedKillError;
        private bool? _jobKilled, _returnedKilled;
        private JobAccountingQuery? _baseline, _createdJob, _finalBefore, _finalAfter;
        private JobPidQuery? _finalPids;
        private int? _exitCode;
        private long? _exitTime;
        private string? _cleanupError;
        private int _cleanupNativeError;
        private AccountingRejection? _finalRejection;

        public async Task RunAsync(string output, CancellationToken caller)
        {
            _armed = Stopwatch.GetTimestamp();
            _budget = new OfflineMfBudget(_armed, Stopwatch.Frequency);
            _watchdog = new Thread(() =>
            {
                while (!_shutdown.Wait(2))
                {
                    long stop = _budget.FirstStop;
                    if (stop == 0 && (caller.IsCancellationRequested || Stopwatch.GetElapsedTime(_armed) >= TimeSpan.FromSeconds(20)))
                    { StartStop(); Kill(); _ = _work.CancelAsync(); }
                    else if (stop != 0 && Stopwatch.GetElapsedTime(stop) >= TimeSpan.FromMilliseconds(250)) Kill();
                }
            }) { IsBackground = true, Name = "RoomFlow OfflineMf independent parent deadline" };
            _watchdog.Start(); // BEFORE creation/setup/native worker; no pipe/MF call runs on this path.
            try
            {
                _job = CreateJobObjectW(0, null); Valid(_job);
                var limits = new ExtendedLimits { Basic = new BasicLimits { Flags = JobFlags, ActiveProcesses = 2 }, JobMemory = 512u * 1024 * 1024 };
                Check(SetInformationJobObject(_job, 9, ref limits, (uint)Marshal.SizeOf<ExtendedLimits>()));
                _baseline = QueryAccounting(_job); var baselinePids = QueryPidEvidence(_job);
                if (!_baseline.Succeeded || _baseline.TotalProcesses != 0 || _baseline.ActiveProcesses != 0 || !baselinePids.Succeeded || baselinePids.Listed != 0) throw new InvalidDataException("Offline MF baseline rejected.");
                string prefix = "RoomFlow-OfflineMf-" + Guid.NewGuid().ToString("N");
                using var current = WindowsIdentity.GetCurrent(); string sid = current.User?.Value ?? throw new InvalidDataException("Missing current-user identity.");
                _control = Pipe(prefix + "-C", sid); _data = Pipe(prefix + "-D", sid);
                _parent = OpenProcess(QueryAndSynchronize, true, (uint)Environment.ProcessId); Valid(_parent);
                var parent = new InertProcessIdentity(Environment.ProcessId, CreationTime(_parent));
                byte[] input = OfflineMfInput.Create();
                if (OfflineMfInput.Hash(input) != package.Manifest.InputSha256) throw new InvalidDataException("Offline MF synthetic input pin rejected.");
                var bootstrap = new OfflineMfBinding(0, 0, parent.ProcessId, parent.CreationTime, Guid.NewGuid(), Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),
                    package.Manifest.Source.ToUpperInvariant(), package.ManifestHash, OfflineMfInput.Hash(input), _budget.WorkDue, Stopwatch.Frequency, input.Length);
                Create(prefix, bootstrap, parent);
                if (_budget.FirstStop != 0) throw new OperationCanceledException("Offline MF stopped before resume.");
                Check(ResumeThread(_thread!) != uint.MaxValue);
                _io = ExchangeAsync(input, sid, output); await _io.ConfigureAwait(false);
            }
            catch (Exception error) { _workError = error; throw; }
        }

        private void Create(string prefix, OfflineMfBinding bootstrap, InertProcessIdentity parent)
        {
            Check(GetHandleInformation(_job!, out uint jobFlags)); Check(GetHandleInformation(_parent!, out uint parentFlags));
            if ((jobFlags & 1) != 0 || (parentFlags & 1) == 0) throw new InvalidDataException("Offline MF inheritance rejected.");
            nuint size = 0; InitializeProcThreadAttributeList(0, 2, 0, ref size);
            if (size is 0 or > 65536) throw new InvalidDataException("Offline MF attribute capacity rejected.");
            nint attrs = Marshal.AllocHGlobal((int)size), jobs = Marshal.AllocHGlobal(IntPtr.Size), handles = Marshal.AllocHGlobal(IntPtr.Size); bool initialized = false;
            nint environment = 0;
            try
            {
                Check(InitializeProcThreadAttributeList(attrs, 2, 0, ref size)); initialized = true;
                Marshal.WriteIntPtr(jobs, _job!.DangerousGetHandle()); Marshal.WriteIntPtr(handles, _parent!.DangerousGetHandle());
                Check(UpdateProcThreadAttribute(attrs, 0, JobList, jobs, (nuint)IntPtr.Size, 0, 0));
                Check(UpdateProcThreadAttribute(attrs, 0, HandleList, handles, (nuint)IntPtr.Size, 0, 0));
                var profile = InertLaunchContract.Arguments(parent);
                var startup = new StartupInfoEx { Startup = new StartupInfo { Size = (uint)Marshal.SizeOf<StartupInfoEx>(), Flags = profile.StartupFlags,
                    ShowWindow = profile.ShowWindow, StdIn = (nint)profile.StandardInput, StdOut = (nint)profile.StandardOutput, StdError = (nint)profile.StandardError }, Attributes = attrs };
                string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                environment = Marshal.StringToHGlobalUni("SystemRoot=" + windows + "\0windir=" + windows + "\0\0");
                string[] args = [package.HelperPath, "--owned-offline-mf", prefix + "-C", prefix + "-D", _parent.DangerousGetHandle().ToInt64().ToString("X", CultureInfo.InvariantCulture), Convert.ToHexString(bootstrap.Bootstrap())];
                if (_budget!.FirstStop != 0 || _work.IsCancellationRequested) throw new OperationCanceledException();
                bool success = CreateProcessW(package.HelperPath, new StringBuilder(string.Join(' ', args.Select(ContainmentArguments.Quote))), 0, 0, true,
                    profile.CreationFlags, environment, package.DirectoryPath, ref startup, out var returned);
                int error = success ? 0 : Marshal.GetLastWin32Error();
                if (!success) throw new System.ComponentModel.Win32Exception(error); // Failed PROCESS_INFORMATION is never used.
                _process = new(returned.Process, true); _thread = new(returned.Thread, true); _created = true; // Retain BEFORE metadata.
                if (_budget.FirstStop != 0) KillReturned();
                var child = new InertProcessIdentity(checked((int)returned.ProcessId), CreationTime(_process));
                if (GetProcessId(_process) != child.ProcessId || ImagePath(_process) != package.HelperPath) throw new InvalidDataException("Offline MF returned identity rejected.");
                Check(IsProcessInJob(_process, _job, out _member)); if (!_member) throw new InvalidDataException("Offline MF creation-time membership rejected.");
                _createdJob = QueryAccounting(_job); var pids = QueryPidEvidence(_job);
                if (!_createdJob.Succeeded || _createdJob.TotalProcesses != 1 || _createdJob.ActiveProcesses != 1 || !pids.Succeeded || pids.Listed != 1 || pids.Pids[0] != child.ProcessId)
                    throw new InvalidDataException("Offline MF creation accounting rejected.");
                _binding = bootstrap with { ChildPid = child.ProcessId, ChildCreated = child.CreationTime };
            }
            finally
            { if (initialized) DeleteProcThreadAttributeList(attrs); Marshal.FreeHGlobal(attrs); Marshal.FreeHGlobal(jobs); Marshal.FreeHGlobal(handles); if (environment != 0) Marshal.FreeHGlobal(environment); GC.KeepAlive(_job); GC.KeepAlive(_parent); }
        }

        private async Task ExchangeAsync(byte[] input, string sid, string output)
        {
            var binding = _binding!; var token = _work.Token;
            await Task.WhenAll(_control!.WaitForConnectionAsync(token), _data!.WaitForConnectionAsync(token)).ConfigureAwait(false);
            await OfflineMfClientFirstAdmission.ReadThenVerifyPeersAsync(_control, _data, () => { Peer(_control, sid); Peer(_data, sid); }, token).ConfigureAwait(false);
            var hello = await ReadAsync(_control, token).ConfigureAwait(false);
            if (hello.Kind != OfflineMfKind.Hello) throw new InvalidDataException("Offline MF Hello rejected.");
            var admission = new OfflineMfAdmission(binding); admission.Hello(hello.Binding, Stopwatch.GetTimestamp());
            admission.Permit(OfflineMfKind.OfflineMf, binding, Stopwatch.GetTimestamp());
            await _control.WriteAsync(binding.Encode(OfflineMfKind.OfflineMf), token).ConfigureAwait(false);
            var ready = await ReadAsync(_control, token).ConfigureAwait(false);
            if (ready.Kind != OfflineMfKind.Ready || ready.Binding != binding) throw new InvalidDataException("Offline MF Ready rejected.");
            // Control completion is read independently from the bounded PCM producer/writer.
            var completion = ReadAsync(_control, token); _completion = completion;
            var window = new OfflinePcmWindow();
            for (int offset = 0; offset < input.Length; offset += OfflinePcmWindow.MaximumPayload)
            {
                byte[] frame = window.Queue(input.AsSpan(offset, Math.Min(OfflinePcmWindow.MaximumPayload, input.Length - offset)));
                try
                {
                    await _data.WriteAsync(frame, token).ConfigureAwait(false); byte[] ack = new byte[8]; await _data.ReadExactlyAsync(ack, token).ConfigureAwait(false);
                    window.Acknowledge(BinaryPrimitives.ReadUInt64LittleEndian(ack));
                }
                catch { window.UncertainSubmission(); admission.Cancel(); throw; }
            }
            await _data.WriteAsync(window.End(), token).ConfigureAwait(false);
            byte[] length = new byte[4]; await _data.ReadExactlyAsync(length, token).ConfigureAwait(false); int bytes = BinaryPrimitives.ReadInt32LittleEndian(length);
            if (bytes is <= 0 or > 4096) throw new InvalidDataException("Offline MF result capacity rejected.");
            byte[] result = new byte[bytes]; await _data.ReadExactlyAsync(result, token).ConfigureAwait(false);
            var completed = await completion.ConfigureAwait(false);
            if (completed.Kind != OfflineMfKind.Completed || completed.Binding != binding || Stopwatch.GetTimestamp() >= binding.WorkDue) throw new InvalidDataException("Offline MF completion rejected.");
            // Preserve the bounded original even when schema/numerical checks reject it.
            File.WriteAllBytes(Path.Combine(output, "codec-measurements.json"), result);
            OfflineMfMeasurements.Validate(result, package.Manifest.Source, input.Length / 4);
            _completed = true;
        }
        private void Peer(NamedPipeServerStream pipe, string sid)
        {
            Check(GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint peer));
            if (_binding is null || peer != _binding.ChildPid || _process is null || CreationTime(_process) != _binding.ChildCreated || WaitForSingleObject(_process, 0) != 258)
                throw new InvalidDataException("Offline MF pipe identity rejected.");
            Check(ProcessIdToSessionId(peer, out uint actual)); Check(ProcessIdToSessionId((uint)Environment.ProcessId, out uint expected));
            string? actualSid = null; pipe.RunAsClient(() => { using var id = WindowsIdentity.GetCurrent(); actualSid = id.User?.Value; });
            if (actual != expected || actualSid != sid) throw new InvalidDataException("Offline MF pipe session/user rejected.");
        }
        private static NamedPipeServerStream Pipe(string name, string sid)
        {
            Check(ConvertStringSecurityDescriptorToSecurityDescriptorW($"D:P(A;;GA;;;{sid})", 1, out nint sd, out _));
            try
            {
                var security = new SecurityAttributes { Length = (uint)Marshal.SizeOf<SecurityAttributes>(), Descriptor = sd, Inherit = false };
                var handle = CreateNamedPipeW(@"\\.\pipe\" + name, 3 | 0x40000000 | 0x00080000, 8, 1, 65536, 65536, 0, ref security);
                try { Valid(handle); return new NamedPipeServerStream(PipeDirection.InOut, true, false, handle); } catch { handle.Dispose(); throw; }
            }
            finally { LocalFree(sd); }
        }
        private static async Task<(OfflineMfKind Kind, OfflineMfBinding Binding)> ReadAsync(Stream pipe, CancellationToken token)
        { byte[] bytes = new byte[OfflineMfBinding.PacketBytes]; await pipe.ReadExactlyAsync(bytes, token).ConfigureAwait(false); return OfflineMfBinding.Decode(bytes); }
        private void StartStop() => _budget!.Stop(Stopwatch.GetTimestamp());
        private TimeSpan Remaining => _budget!.RemainingReap(Stopwatch.GetTimestamp());
        private void KillReturned()
        {
            if (_process is { IsClosed: false } && Interlocked.CompareExchange(ref _returnedKillAttempt, 1, 0) == 0)
                _returnedKilled = TerminateReturnedSuspendedProcess(_process, out _returnedKillError);
        }
        private void Kill()
        {
            if (_job is { IsClosed: false } && Interlocked.CompareExchange(ref _jobKillAttempt, 1, 0) == 0)
            { _jobKilled = TerminateJobObject(_job, 0x504f33); _jobKillError = _jobKilled == true ? 0 : Marshal.GetLastWin32Error(); }
            if (_created && !_member) KillReturned(); // Successful returned handles only, no PID/new rights/fallback.
        }
        public async Task<bool> CleanupAsync()
        {
            StartStop();
            try
            {
                if (_control?.IsConnected == true && _binding is not null)
                {
                    using var soft = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
                    try { await _control.WriteAsync(_binding.Encode(OfflineMfKind.Stop), soft.Token).ConfigureAwait(false); } catch { }
                }
                await _work.CancelAsync().WaitAsync(Remaining).ConfigureAwait(false);
                if (_io is not null) { try { await _io.WaitAsync(Remaining).ConfigureAwait(false); } catch { } }
                if (_completion is not null) { try { await _completion.WaitAsync(Remaining).ConfigureAwait(false); } catch { } }
                if (_io?.IsCompleted == false || _completion?.IsCompleted == false) throw new IOException("Offline MF I/O did not drain.");
                while (_process is not null && WaitForSingleObject(_process, 0) != 0 && Remaining > TimeSpan.Zero) await Task.Delay(1).ConfigureAwait(false);
                if (_process is not null)
                {
                    if (WaitForSingleObject(_process, 0) != 0) throw new IOException("Root exit not confirmed.");
                    Check(GetExitCodeProcess(_process, out uint exit)); _exitCode = unchecked((int)exit); _exitTime = ExitTime(_process);
                }
                _control?.Dispose(); _data?.Dispose(); _thread?.Dispose(); _process?.Dispose(); _thread = null; _process = null;
                _released = Stopwatch.GetTimestamp();
                if (_job is not null)
                {
                    _finalBefore = QueryAccounting(_job); _finalPids = QueryPidEvidence(_job); _finalAfter = QueryAccounting(_job);
                    uint total = _created ? 1u : 0u;
                    _finalRejection = OfflineMfCleanup.FinalEmpty(_finalBefore, _finalPids, _finalAfter, total);
                    if (_finalRejection is not null) throw new ProcessAccountingRejectedException(_finalRejection);
                }
                if (_jobKillError != 0 || _returnedKillError != 0 || Remaining <= TimeSpan.Zero) throw new IOException("Offline MF reap failed/deadline.");
                _shutdown.Set(); if (_watchdog is not null && !_watchdog.Join(Math.Max(1, (int)Remaining.TotalMilliseconds))) throw new IOException("Deadline worker did not drain.");
                if (_jobKillError != 0 || _returnedKillError != 0 || Remaining <= TimeSpan.Zero) throw new IOException("Offline MF final reap confirmation failed.");
                _parent?.Dispose(); _job?.Dispose(); _work.Dispose(); _shutdown.Dispose();
                _resourcesReleased = Stopwatch.GetTimestamp();
                if (Remaining <= TimeSpan.Zero) throw new IOException("Offline MF resource release exceeded the original reap budget.");
                return true;
            }
            catch (Exception error) { _cleanupError = error.GetType().Name; _cleanupNativeError = (error as System.ComponentModel.Win32Exception)?.NativeErrorCode ?? _finalRejection?.NativeError ?? 0; Kill(); return false; }
        }
        public void EnsureSuccessfulCompletion()
        {
            if (!OfflineMfCleanup.SuccessfulExit(_completed, _exitCode, _jobKilled, _returnedKilled, _budget?.FirstStop ?? 0, _budget?.WorkDue ?? 0))
                throw new IOException("Offline MF helper did not complete with a natural successful exit.");
        }
        public void Save(string output, bool reaped, bool executionReleased, Exception? executionError) => File.WriteAllText(Path.Combine(output, "supervisor-result.json"), JsonSerializer.Serialize(new
        {
            Source = package.Manifest.Source, Manifest = package.ManifestHash, Mode = "OfflineMf", CodecCompleted = _completed,
            ResultSucceeded = reaped && executionReleased && executionError is null && OfflineMfCleanup.SuccessfulExit(_completed, _exitCode, _jobKilled, _returnedKilled, _budget?.FirstStop ?? 0, _budget?.WorkDue ?? 0),
            WorkError = _workError?.GetType().Name, WorkNativeError = (_workError as System.ComponentModel.Win32Exception)?.NativeErrorCode,
            CodecErrorStage = (_workError as OfflineMfCodecException)?.Stage, CodecHresult = (_workError as OfflineMfCodecException)?.NativeHresult, CodecShutdownHresult = (_workError as OfflineMfCodecException)?.ShutdownHresult,
            CodecErrorCycle = (_workError as OfflineMfCodecException)?.CycleIndex,
            CleanupError = _cleanupError, CleanupNativeError = _cleanupNativeError, FinalAccountingRejection = _finalRejection,
            Reaped = reaped, OwnershipReleased = reaped, ExecutionExclusionReleased = executionReleased,
            ExecutionExclusionError = executionError?.GetType().Name, ExecutionExclusionHresult = executionError?.HResult, AudioQualified = false,
            ArmedAt = _armed, FirstStop = _budget?.FirstStop, ReferencesReleasedAt = _released, Frequency = Stopwatch.Frequency,
            ResourcesReleasedAt = _resourcesReleased,
            WorkMilliseconds = _budget?.FirstStop > 0 ? (_budget.FirstStop - _armed) * 1000.0 / Stopwatch.Frequency : (double?)null,
            ReapMilliseconds = _resourcesReleased > 0 ? (_resourcesReleased - _budget!.FirstStop) * 1000.0 / Stopwatch.Frequency : (double?)null,
            ChildPid = _binding?.ChildPid, ChildCreated = _binding?.ChildCreated,
            PermitBindingSha256 = _binding is null ? null : Convert.ToHexString(SHA256.HashData(_binding.Encode(OfflineMfKind.Hello))),
            Baseline = _baseline, CreatedJob = _createdJob, FinalBefore = _finalBefore, FinalPids = _finalPids, FinalAfter = _finalAfter,
            ActualRootExit = _exitCode, ActualRootExitTime = _exitTime, JobTerminationSucceeded = _jobKilled, JobTerminationError = _jobKillError,
            ReturnedTerminationSucceeded = _returnedKilled, ReturnedTerminationError = _returnedKillError
        }, new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } }));
    }
}
