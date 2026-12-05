using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;
using RoomFlow.AirPlay.Containment;
using static RoomFlow.AirPlay.Containment.WindowsContainmentNative;

namespace RoomFlow.AirPlay.OfflineMf;

// Dormant explicit CLI only. Retains launch/announced process handles, NEVER a Job handle.
[SupportedOSPlatform("windows")]
public sealed class OfflineMfOuterObserver
{
    private sealed record Retained(InertProcessIdentity Identity, SafeFileHandle Handle, long At);
    private readonly List<Retained> _children = [];
    private readonly List<OfflineMfRetainedExit> _exits = [];
    private readonly HashSet<SafeFileHandle> _killAttempted = [];
    private readonly object _sync = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly List<OfflineMfCheckpoint> _checkpoints = [];
    private SafeFileHandle? _owner, _thread;
    private InertProcessIdentity? _ownerIdentity;
    private volatile bool _forced; private int _started;
    private long _outerStarted, _firstStop, _deathRequested, _deathReturned, _ownerExitAt;
    private int? _ownerCode;
    private long? _ownerExitTime;
    private string? _error;

    public async Task<bool> RunAsync(string manifest, string manifestHash, string source, string requestedOutput, OfflineMfCase value)
    {
        if (Interlocked.Exchange(ref _started, 1) != 0) throw new InvalidOperationException("Observer is single-use.");
        _outerStarted = Stopwatch.GetTimestamp();
        var deadline = new OfflineMfOuterDeadline(_outerStarted, Stopwatch.Frequency, ForceCleanup, () => _stop.Cancel(), () => TerminateCurrentProcess(98));
        bool accepted;
        // Package metadata, evidence preparation and package/reference finalization are inside the same hard clock.
        using (var package = new OfflineMfPackage(manifest, manifestHash, source))
            accepted = await ObserveAsync(package, package.Evidence(requestedOutput), value, deadline).ConfigureAwait(false);
        return deadline.Complete() && accepted;
    }

    private async Task<bool> ObserveAsync(OfflineMfPackage package, string output, OfflineMfCase value, OfflineMfOuterDeadline deadline)
    {
        string ownerOutput = Path.Combine(output, "owner");
        using var self = OpenProcess(QueryAndSynchronize, false, (uint)Environment.ProcessId); Valid(self);
        var run = new OfflineMfRun(Guid.NewGuid(), value, package.Manifest.Source, package.ManifestHash,
            new(Environment.ProcessId, CreationTime(self)));
        OfflineMfInertContract.Write(output, "request", new { Schema = 1, Run = run, Policy = OfflineMfInertContract.Policy(value), OuterStarted = _outerStarted,
            Frequency = Stopwatch.Frequency, WorkMilliseconds = 20000, OneReapMilliseconds = 3000, OwnerMilliseconds = 30000, OuterMilliseconds = 35000,
            Source = package.Manifest.Source, Manifest = package.ManifestHash, AllowCodec = value == OfflineMfCase.Codec });
        bool accepted = false; TerminationLatch? latch = null; bool replacementDuring = false, replacementAfter = false;
        long? markerBytes = null; string? markerHash = null;
        try
        {
            Launch(package, output, ownerOutput, run);
            int sequence = 0;
            while (WaitForSingleObject(_owner!, 0) == 258)
            {
                _stop.Token.ThrowIfCancellationRequested();
                string path = Path.Combine(ownerOutput, "checkpoint-" + sequence + ".json");
                if (File.Exists(path))
                {
                    var checkpoint = OfflineMfInertContract.Read<OfflineMfCheckpoint>(path);
                    OfflineMfInertContract.ValidateCheckpoint(checkpoint, run, _ownerIdentity!, sequence, Stopwatch.GetTimestamp());
                    if (checkpoint.Frequency != Stopwatch.Frequency) throw new InvalidDataException("Checkpoint clock mismatch.");
                    latch ??= new TerminationLatch(Path.Combine(ownerOutput, "first-stop.bin"), false);
                    RetainAndCover(package, checkpoint, output);
                    _checkpoints.Add(checkpoint);
                    if (latch.Read() != 0) throw new InvalidDataException("Stop already latched.");
                    if (value == OfflineMfCase.UncertainCleanup && sequence == 2) replacementDuring = RejectReplacement(package);
                    if (OfflineMfInertContract.DeathPoint(value) == checkpoint.Phase)
                    {
                        // Instrumented paused owner. Fresh complete coverage; no kill on partial/inaccessible evidence.
                        long sample = Stopwatch.GetTimestamp();
                        OfflineMfInertContract.ValidateCheckpoint(checkpoint, run, _ownerIdentity!, sequence, sample);
                        if (latch.Read() != 0 || _children.Any(c => WaitForSingleObject(c.Handle, 0) != 258)) throw new InvalidDataException("Death point changed.");
                        _deathRequested = Stopwatch.GetTimestamp(); StopAt(_deathRequested);
                        if (Stopwatch.GetElapsedTime(sample, _deathRequested) > TimeSpan.FromMilliseconds(25)) throw new InvalidDataException("Death admission observation gap.");
                        TerminateObservedInertProcess(_owner!, Path.Combine(package.DirectoryPath, package.Manifest.Supervisor), _ownerIdentity!.CreationTime);
                        _deathReturned = Stopwatch.GetTimestamp();
                        if (Stopwatch.GetElapsedTime(sample, _deathReturned) > TimeSpan.FromMilliseconds(25)) throw new InvalidDataException("Death call observation gap.");
                        OfflineMfInertContract.Write(output, "death-request", new { Run = run, Checkpoint = checkpoint, SampleAt = sample, RequestedAt = _deathRequested, ReturnedAt = _deathReturned });
                        break;
                    }
                    OfflineMfInertContract.Write(ownerOutput, "ack-" + sequence, new OfflineMfAcknowledgement(run.Run, sequence,
                        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))));
                    sequence++;
                }
                await Task.Delay(1, _stop.Token).ConfigureAwait(false);
            }
            StopAt(Stopwatch.GetTimestamp());
            await ObserveExitsAsync().ConfigureAwait(false);
            if (_deathRequested != 0)
            {
                byte[] marker = File.ReadAllBytes(Path.Combine(package.Manifest.Workspace, "artifacts", "containment-evidence", ".execution.lock"));
                markerBytes = marker.Length; markerHash = Convert.ToHexString(SHA256.HashData(marker));
                if (markerBytes != 32) throw new InvalidDataException("Death quarantine marker unavailable.");
                replacementAfter = RejectReplacement(package);
                accepted = replacementAfter && !_forced && _ownerCode == 0x504f33 && latch?.Read() == 0 && _exits.Count == _children.Count &&
                    _exits.All(x => x.Code == 0x504f33 && x.ObservedAt >= _deathRequested && x.ReleasedAt >= x.ObservedAt &&
                        Stopwatch.GetElapsedTime(_deathRequested, x.ReleasedAt) <= TimeSpan.FromSeconds(3));
            }
            else
            {
                if (value == OfflineMfCase.UncertainCleanup)
                {
                    replacementAfter = RejectReplacement(package);
                    byte[] marker = File.ReadAllBytes(Path.Combine(package.Manifest.Workspace, "artifacts", "containment-evidence", ".execution.lock"));
                    markerBytes = marker.Length; markerHash = Convert.ToHexString(SHA256.HashData(marker));
                    if (markerBytes != 32) throw new InvalidDataException("Persistent quarantine marker unavailable.");
                }
                accepted = !_forced && OfflineMfInertOracle.ValidateOwner(File.ReadAllBytes(Path.Combine(ownerOutput, "supervisor-result.json")),
                    run, _ownerCode, _exits.ToArray(), replacementDuring, replacementAfter, _checkpoints, Stopwatch.Frequency, _ownerExitAt);
            }
        }
        catch (Exception error) { _error = error.GetType().Name; accepted = false; }
        finally
        {
            // Failure cleanup is recorded separately, cannot qualify or reset the once-only observation.
            if ((_owner is not null && WaitForSingleObject(_owner, 0) != 0) || _children.Any(c => !c.Handle.IsClosed && WaitForSingleObject(c.Handle, 0) != 0))
            {
                ForceCleanup();
                try { await ObserveExitsAsync().ConfigureAwait(false); } catch (Exception error) { _error ??= error.GetType().Name; }
            }
            long stopLatch = latch?.Read() ?? -1; latch?.Dispose();
            foreach (var child in _children) child.Handle.Dispose();
            _owner?.Dispose(); _thread?.Dispose(); long released = Stopwatch.GetTimestamp();
            self.Dispose();
            accepted &= !_forced && !deadline.Forced && Stopwatch.GetElapsedTime(_outerStarted, released) <= TimeSpan.FromSeconds(35);
            OfflineMfInertContract.Write(output, "outer-result", new { Schema = 1, Run = run, AcceptedObservedScopeOnly = accepted, Error = _error,
                OuterStarted = _outerStarted, FirstStop = _firstStop, Frequency = Stopwatch.Frequency, ReleasedAt = released,
                Owner = _ownerIdentity, OwnerCode = _ownerCode, OwnerExitTime = _ownerExitTime, OwnerExitObservedAt = _ownerExitAt,
                DeathRequested = _deathRequested, DeathReturned = _deathReturned, StopLatchAfterExit = stopLatch, Children = _exits,
                ExclusionMarkerBytes = markerBytes, ExclusionMarkerSha256 = markerHash,
                ForcedCleanup = _forced, ReplacementRejectedDuring = replacementDuring, ReplacementRejectedAfter = replacementAfter,
                PostDeathEmptyJobMeasured = false, OwnerResourceReleaseMeasuredAfterDeath = false, LiteralKernelInterval = "INDETERMINATE", AudioQualified = false });
        }
        return accepted;
    }

    private void Launch(OfflineMfPackage package, string output, string ownerOutput, OfflineMfRun run)
    {
        string image = Path.Combine(package.DirectoryPath, package.Manifest.Supervisor);
        string[] args = [image, "--owned-reviewed-offline-path", Path.Combine(package.DirectoryPath, "offline-mf-manifest.json"), package.ManifestHash,
            package.Manifest.Source, ownerOutput, run.Case.ToString(), run.Run.ToString("D"), run.Observer.ProcessId.ToString(CultureInfo.InvariantCulture),
            run.Observer.CreationTime.ToString(CultureInfo.InvariantCulture)];
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows), tmp = Path.Combine(output, "tmp"); Directory.CreateDirectory(tmp);
        nint environment = Marshal.StringToHGlobalUni(string.Join('\0', new[] { "COMPlus_EnableDiagnostics=0", "DOTNET_EnableDiagnostics=0", "SystemRoot=" + windows, "TEMP=" + tmp, "TMP=" + tmp, "windir=" + windows }) + "\0\0");
        try
        {
            var startup = new StartupInfoEx { Startup = new StartupInfo { Size = (uint)Marshal.SizeOf<StartupInfo>(), Flags = 1 } };
            long started = Stopwatch.GetTimestamp();
            bool success = CreateProcessW(image, new StringBuilder(string.Join(' ', args.Select(ContainmentArguments.Quote))), 0, 0, false,
                DetachedProcess | UnicodeEnvironment, environment, package.DirectoryPath, ref startup, out var returned);
            int error = success ? 0 : Marshal.GetLastWin32Error();
            if (!success) throw new System.ComponentModel.Win32Exception(error);
            // Raw creation-return handles retained BEFORE the first metadata query; no Process.Start/PID reopening.
            lock (_sync) { _owner = new(returned.Process, true); _thread = new(returned.Thread, true); }
            long returnedAt = Stopwatch.GetTimestamp(); _ownerIdentity = new(checked((int)returned.ProcessId), CreationTime(_owner));
            if (GetProcessId(_owner) != returned.ProcessId || ImagePath(_owner) != image) throw new InvalidDataException("Owner launch identity rejected.");
            OfflineMfInertContract.Write(output, "launch", new { Run = run, Owner = _ownerIdentity, StartedAt = started, ReturnedAt = returnedAt,
                RetainedAt = Stopwatch.GetTimestamp(), Image = image, Sha256 = package.Manifest.Files.Single(f => f.Path == package.Manifest.Supervisor).Sha256,
                CreationFlags = DetachedProcess | UnicodeEnvironment, HandlesInherited = false, ObserverOwnsJobHandle = false });
        }
        finally { Marshal.FreeHGlobal(environment); }
    }
    private void RetainAndCover(OfflineMfPackage package, OfflineMfCheckpoint checkpoint, string output)
    {
        lock (_sync)
        {
            if (_children.Any(x => !checkpoint.Children.Contains(x.Identity))) throw new InvalidDataException("Retained inventory disappeared.");
            foreach (var identity in checkpoint.Children)
            {
                var retained = _children.SingleOrDefault(c => c.Identity == identity);
                if (retained is null)
                {
                    var handle = OpenProcess(QueryAndSynchronize | 1, false, checked((uint)identity.ProcessId));
                    try
                    {
                        Valid(handle);
                        if (CreationTime(handle) != identity.CreationTime || ImagePath(handle) != package.HelperPath ||
                            ParentPidOf(identity.ProcessId) != (_children.Count == 0 ? _ownerIdentity!.ProcessId : _children[0].Identity.ProcessId))
                            throw new InvalidDataException("Announced child identity rejected.");
                        retained = new(identity, handle, Stopwatch.GetTimestamp()); _children.Add(retained);
                    }
                    catch { handle.Dispose(); throw; }
                }
                if (WaitForSingleObject(retained.Handle, 0) != 258) throw new InvalidDataException("Child is not live at checkpoint.");
            }
            OfflineMfInertContract.Write(output, "coverage-" + checkpoint.Sequence, new { Checkpoint = checkpoint, Retained = _children.Select(c => new { c.Identity, c.At }),
                CoveredAt = Stopwatch.GetTimestamp(), ObserverOwnsJobHandle = false });
        }
    }
    private void StopAt(long at) => Interlocked.CompareExchange(ref _firstStop, at, 0);
    private void ForceCleanup()
    {
        _forced = true; StopAt(Stopwatch.GetTimestamp());
        lock (_sync)
        {
            foreach (var handle in _children.Select(c => c.Handle).Append(_owner).OfType<SafeFileHandle>())
            {
                if (handle.IsClosed || WaitForSingleObject(handle, 0) == 0 || !_killAttempted.Add(handle)) continue;
                // Only original retained owned/announced handles, no PID discovery or replacement.
                try { TerminateReturnedSuspendedProcess(handle, out _); } catch { }
            }
        }
    }
    private async Task ObserveExitsAsync()
    {
        bool TimeLeft() => Stopwatch.GetElapsedTime(_firstStop) < TimeSpan.FromSeconds(3) && Stopwatch.GetElapsedTime(_outerStarted) < TimeSpan.FromSeconds(35);
        while ((_owner is not null && WaitForSingleObject(_owner, 0) != 0 || _children.Any(c => !c.Handle.IsClosed && WaitForSingleObject(c.Handle, 0) != 0)) && TimeLeft())
            await Task.Delay(1).ConfigureAwait(false);
        if (_owner is not null)
        {
            if (WaitForSingleObject(_owner, 0) != 0) throw new IOException("Owner exit unconfirmed.");
            Check(GetExitCodeProcess(_owner, out uint code)); _ownerCode = unchecked((int)code); _ownerExitTime = ExitTime(_owner); _ownerExitAt = Stopwatch.GetTimestamp();
        }
        foreach (var child in _children.Where(c => !c.Handle.IsClosed))
        {
            if (WaitForSingleObject(child.Handle, 0) != 0) throw new IOException("Retained child exit unconfirmed.");
            Check(GetExitCodeProcess(child.Handle, out uint code)); long time = ExitTime(child.Handle), observed = Stopwatch.GetTimestamp(); child.Handle.Dispose();
            _exits.Add(new(child.Identity, child.At, observed, unchecked((int)code), time, Stopwatch.GetTimestamp()));
        }
        if (!TimeLeft()) throw new IOException("Original outer reap deadline exceeded.");
    }
    private static bool RejectReplacement(OfflineMfPackage package)
    {
        try { using var replacement = ContainmentExecutionLock.Acquire(Path.Combine(package.Manifest.Workspace, "artifacts", "containment-evidence", ".execution.lock")); return false; }
        catch (IOException) { return true; } // file/marker remains untouched; no helper reservation or new process
    }
}
