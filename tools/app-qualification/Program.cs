using System.Security.Cryptography;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using RoomFlow.AirPlay.Runtime;
using RoomFlow.WindowsAudio;
using RoomFlow.App;
using RoomFlow.Application;
using RoomFlow.Core;

namespace RoomFlow.AppQualification;

// This executable is never invoked by a build. Independently review the exact
// source, package and argv before real use. Only guarded-mute changes endpoint
// mute through the actual production guardian. No RTSP, credentials, generated
// sound or PCM persistence is implemented in these production checkpoints.
internal static class Program
{
    private static readonly JsonSerializerOptions Json = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        IncludeFields = true,
        MaxDepth = 4,
        WriteIndented = true
    };

    public static async Task<int> Main(string[] args)
    {
        if (args.Length != 10 || args[0] != "--package" || args[2] != "--host-sha256" ||
            args[4] != "--source-sha256" || args[6] != "--case" || args[8] != "--output" ||
            args[7] is not ("host-lifecycle" or "system-capture" or "guarded-mute") || !Hash(args[3]) || !Hash(args[5]))
        {
            Console.Error.WriteLine("Use the independently reviewed exact package, hashes, case and new output directory.");
            return 2;
        }

        OwnedNativeProcess? owner = null;
        NativeHostConnection? connection = null;
        Task? consumer = null;
        Task? creation = null;
        using var frameStop = new CancellationTokenSource();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var result = new Receipt { Case = args[7], HostSha256 = args[3].ToUpperInvariant(), SourceManifestSha256 = args[5].ToUpperInvariant() };
        string? output = null;
        FileStream? claim = null;
        try
        {
            string package = LocalPath(args[1]);
            output = LocalPath(args[9]);
            if (!Directory.Exists(package) || Directory.Exists(output) || File.Exists(output)) throw new InvalidDataException("Invalid candidate paths.");
            var manifestBytes = File.ReadAllBytes(Path.Combine(package, "roomflow-host-manifest.json"));
            if (manifestBytes.Length is 0 or > 4096) throw new InvalidDataException("Invalid host manifest size.");
            using var document = JsonDocument.Parse(manifestBytes);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var field in document.RootElement.EnumerateObject())
                if (!names.Add(field.Name)) throw new InvalidDataException("Duplicate manifest field.");
            var manifest = JsonSerializer.Deserialize<Manifest>(manifestBytes, Json) ?? throw new InvalidDataException("Missing host manifest.");
            if (manifest.Schema != 1 || manifest.Executable != "roomflow-host.exe" || manifest.Protocol != 1 || manifest.Backend != "mf-aac" ||
                !StringComparer.OrdinalIgnoreCase.Equals(manifest.Sha256, result.HostSha256) ||
                !StringComparer.OrdinalIgnoreCase.Equals(manifest.SourceManifestSha256, result.SourceManifestSha256))
                throw new InvalidDataException("The package does not match the reviewed pins.");
            string executable = LocalPath(Path.Combine(package, manifest.Executable));
            using (var image = File.OpenRead(executable))
                if (Convert.ToHexString(SHA256.HashData(image)) != result.HostSha256) throw new InvalidDataException("The host binary changed.");

            // Atomic directory establishment: an existing/racing output is never
            // adopted or merged. Leave only our uniquely named staging on failure.
            string parent = Path.GetDirectoryName(output) ?? throw new InvalidDataException("Missing output parent.");
            if (!Directory.Exists(parent)) throw new DirectoryNotFoundException();
            string staging = output + ".creating-" + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(staging);
            Directory.Move(staging, output);
            claim = new FileStream(Path.Combine(output, "run.claim"), FileMode.CreateNew, FileAccess.Write, FileShare.None);

            if (result.Case == "guarded-mute")
            {
                await RunGuardedMuteAsync(package, result, deadline.Token);
            }
            else
            {
                owner = new(executable, result.HostSha256, engine: true);
                // Keep the owner visible to cleanup even if a native creation call
                // stalls. The deadline must run independently of that native thread.
                creation = Task.Run(owner.Start);
                await creation.WaitAsync(deadline.Token);
                result.ProcessId = owner.ProcessId;
                result.CreationFileTime = owner.CreationFileTime;
                connection = new(owner.Input, owner.Output);
                await connection.Hello.WaitAsync(TimeSpan.FromSeconds(5), deadline.Token);
                await connection.CallAsync(new { op = "ping" }, deadline.Token);
                result.HandshakeAccepted = true;
                if (result.Case == "system-capture")
                {
                    connection.EnableCapture();
                    var captureConnection = connection;
                    consumer = Task.Run(async () =>
                    {
                        await foreach (var frame in captureConnection.Frames(frameStop.Token))
                        {
                            // Keep no PCM bytes, hashes, device IDs or timing payloads.
                            Interlocked.Increment(ref result.CapturePackets);
                            Interlocked.Add(ref result.CaptureSamples, frame.Data.Length / 4);
                        }
                    });
                    await connection.CallAsync(new { op = "capture_start" }, deadline.Token, TimeSpan.FromSeconds(10));
                    result.CaptureStartAccepted = true;
                    await Task.Delay(TimeSpan.FromSeconds(3), deadline.Token);
                    await connection.CallAsync(new { op = "capture_stop" }, deadline.Token);
                    connection.DisableCapture();
                    await frameStop.CancelAsync();
                    try { await consumer.WaitAsync(TimeSpan.FromSeconds(2), deadline.Token); }
                    catch (OperationCanceledException) when (frameStop.IsCancellationRequested && !deadline.IsCancellationRequested) { }
                    result.CaptureStopAccepted = true;
                    // Inspect coverage without changing endpoint settings. Hardware
                    // mute matters because software mute cannot cover exclusive mode.
                    var capabilities = await Task.Run(() =>
                    {
                        using var endpoints = new WindowsEndpointMute();
                        var outputs = endpoints.ListActiveOutputs();
                        if (outputs.Count is < 1 or > 256) throw new InvalidDataException("Invalid output inventory.");
                        return (outputs.Count, Muted: outputs.Count(endpoints.GetMute), Hardware: outputs.Count(endpoints.SupportsHardwareMute));
                    }).WaitAsync(deadline.Token);
                    result.ActiveOutputCount = capabilities.Count;
                    result.AlreadyMutedOutputCount = capabilities.Muted;
                    result.HardwareMuteOutputCount = capabilities.Hardware;
                }
                connection.BeginStopping();
                await connection.CallAsync(new { op = "stop" }, deadline.Token);
                result.StopAcknowledged = true;
            }
        }
        catch (Exception error) { result.Failure = Classify(error); }
        finally
        {
            await frameStop.CancelAsync();
            connection?.BeginStopping();
            if (owner is not null)
            {
                try
                {
                    await owner.StopAsync();
                    result.OriginalExited = owner.HasExited;
                    result.OriginalExitCode = owner.ExitCode;
                    result.CleanupSucceeded = result.OriginalExited;
                }
                catch (Exception error) { result.Failure ??= Classify(error); }
                result.CreationPending = creation is not null && !creation.IsCompleted;
            }
            if (consumer is not null)
            {
                try { await consumer.WaitAsync(TimeSpan.FromSeconds(2)); }
                catch (OperationCanceledException) when (frameStop.IsCancellationRequested) { }
                catch (Exception error) { result.Failure ??= Classify(error); }
            }
            bool caseAccepted = result.Case == "guarded-mute"
                ? result.GuardPrepareAcknowledged && result.GuardCommitAcknowledged && result.AllOutputsMutedObserved &&
                    result.GuardRestoreConfirmed && result.BaselineMuteRestored && result.NoPendingJournal &&
                    result.GuardianCreated && result.GuardianProcessId > 0 && result.GuardianCreationFileTime > 0 &&
                    result.GuardianOriginalExited && result.GuardianOriginalExitCode == 0 && !result.GuardianPreparationPending && !result.CredentialAccessAttempted
                : result.StopAcknowledged && (result.Case == "host-lifecycle" || result.CaptureStartAccepted && result.CaptureStopAccepted);
            result.Accepted = result.Failure is null && result.HandshakeAccepted && caseAccepted &&
                result.CleanupSucceeded && !result.CreationPending && result.ProcessId != 0 && result.CreationFileTime > 0 && result.OriginalExitCode == 0 &&
                (result.Case != "guarded-mute" || result.CaptureStartAccepted && result.CaptureStoppedByHostExit);
            if (claim is not null && output is not null)
            {
                byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(result, Json);
                using var receipt = new FileStream(Path.Combine(output, "result.json"), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                receipt.Write(bytes); receipt.Flush(true);
            }
            claim?.Dispose();
        }
        Console.WriteLine(result.Accepted ? "Checkpoint accepted within recorded scope." : "Checkpoint failed; stop the batch and preserve evidence.");
        return result.Accepted ? 0 : 1;
    }

    private static async Task RunGuardedMuteAsync(string package, Receipt result, CancellationToken token)
    {
        string state = LocalPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RoomFlow", "audio-restoration"));
        string journal = Path.Combine(state, "endpoint-mute-v1.json");
        if (File.Exists(journal) || File.Exists(Path.Combine(state, "routing-v1.json")))
            throw new InvalidDataException("A previous audio transaction must remain untouched.");

        Dictionary<string, bool>? baseline = null;
        WindowsEndpointMute? observer = null;
        var credentials = new UnavailableCredentials();
        var host = new NativeAudioHost(new ReceiverRegistry(), credentials, package);
        var routing = new GuardedRoutingSession(host, Path.Combine(package, "RoomFlow.App.exe"));
        using var captureStop = new CancellationTokenSource();
        RoutingLease? lease = null;
        Task? consumer = null;
        try
        {
            var observed = await Task.Run(() =>
            {
                var endpoints = new WindowsEndpointMute();
                try
                {
                    var outputs = endpoints.ListActiveOutputs();
                    if (outputs.Count is < 1 or > 256 || outputs.Distinct(StringComparer.Ordinal).Count() != outputs.Count ||
                        outputs.Any(output => !endpoints.SupportsHardwareMute(output)))
                        throw new InvalidDataException("Full hardware mute coverage was not confirmed.");
                    return (Endpoints: endpoints, States: outputs.ToDictionary(id => id, endpoints.GetMute, StringComparer.Ordinal));
                }
                catch { endpoints.Dispose(); throw; }
            }).WaitAsync(token);
            observer = observed.Endpoints;
            baseline = observed.States;
            if (baseline.Values.All(muted => muted)) throw new InvalidDataException("No initially unmuted output is available for this mutation checkpoint.");
            result.ActiveOutputCount = baseline.Count;
            result.AlreadyMutedOutputCount = baseline.Values.Count(muted => muted);
            result.HardwareMuteOutputCount = baseline.Count;
            var owner = await host.EnsureStartedAsync(token);
            result.ProcessId = owner.ProcessId;
            result.CreationFileTime = owner.CreationFileTime;
            result.HandshakeAccepted = true; // EnsureStarted awaits the real protocol hello.
            lease = await routing.PrepareAsync(token);
            result.GuardPrepareAcknowledged = true;
            consumer = Task.Run(async () =>
            {
                await foreach (var frame in host.StartAsync(WindowsEndpointMuteRouting.CaptureEndpoint, NativeHostConnection.Format, captureStop.Token))
                {
                    if (Volatile.Read(ref result.CommittedCaptureWindow) == 0) continue;
                    Interlocked.Increment(ref result.CapturePackets);
                    Interlocked.Add(ref result.CaptureSamples, frame.Data.Length / 4);
                }
            });
            await host.Ready.WaitAsync(TimeSpan.FromSeconds(10), token);
            result.CaptureStartAccepted = true;
            result.RoutingMutationPossible = true; // Set before a possibly partial Commit.
            await routing.CommitAsync(lease, token);
            result.GuardCommitAcknowledged = true;
            result.AllOutputsMutedObserved = await Task.Run(() => baseline.Keys.All(observer.GetMute)).WaitAsync(token);
            if (!result.AllOutputsMutedObserved) throw new InvalidDataException("Windows did not confirm every output muted.");
            Volatile.Write(ref result.CommittedCaptureWindow, 1);
            Task duration = Task.Delay(TimeSpan.FromSeconds(3), token);
            if (await Task.WhenAny(duration, routing.Failure, consumer) != duration)
                throw new InvalidDataException("Routing observation or capture ended during the committed window.");
            await duration;
            Volatile.Write(ref result.CommittedCaptureWindow, 0);
        }
        finally
        {
            Volatile.Write(ref result.CommittedCaptureWindow, 0);
            await captureStop.CancelAsync();
            try
            {
                await host.StopAsync(CancellationToken.None);
                result.OriginalExited = host.Process.HasExited;
                result.OriginalExitCode = result.OriginalExited ? host.Process.ExitCode : null;
                result.CaptureStoppedByHostExit = result.CaptureStartAccepted && result.OriginalExited;
                result.CleanupSucceeded = result.OriginalExited;
            }
            catch (Exception error) { result.Failure ??= Classify(error); }
            try
            {
                result.CreationPending = host.Process.CreationPending;
                if (host.Process.Created)
                {
                    result.ProcessId = host.Process.ProcessId;
                    result.CreationFileTime = host.Process.CreationFileTime;
                }
            }
            catch (Exception error) { result.Failure ??= Classify(error); }
            if (lease is not null)
            {
                try { await routing.RestoreAsync(lease, CancellationToken.None); result.GuardRestoreConfirmed = true; }
                catch (Exception error) { result.Failure ??= Classify(error); }
            }
            try { await routing.DisposeAsync(); }
            catch (Exception error) { result.Failure ??= Classify(error); }
            result.GuardianPreparationPending = routing.PreparationPending;
            var guardian = routing.GuardianObservation;
            result.GuardianCreated = guardian.Created;
            result.GuardianProcessId = guardian.ProcessId;
            result.GuardianCreationFileTime = guardian.CreationFileTime;
            result.GuardianOriginalExited = guardian.Exited;
            result.GuardianOriginalExitCode = guardian.ExitCode;
            if (consumer is not null)
            {
                try { await consumer.WaitAsync(TimeSpan.FromSeconds(2)); }
                catch (OperationCanceledException) when (captureStop.IsCancellationRequested) { }
                catch (Exception error) { result.Failure ??= Classify(error); }
            }
            if (observer is not null && baseline is not null)
            {
                try
                {
                    result.BaselineMuteRestored = await Task.Run(() =>
                        observer.ListActiveOutputs().Order(StringComparer.Ordinal).SequenceEqual(baseline.Keys.Order(StringComparer.Ordinal), StringComparer.Ordinal) &&
                        baseline.All(pair => observer.GetMute(pair.Key) == pair.Value));
                    result.NoPendingJournal = Directory.Exists(state) && !Directory.EnumerateFiles(state, "endpoint-mute-v1.json").Any();
                }
                catch (Exception error) { result.Failure ??= Classify(error); }
                try { await Task.Run(observer.Dispose); }
                catch (Exception error) { result.Failure ??= Classify(error); }
            }
            result.CredentialAccessAttempted = credentials.AccessAttempted;
        }
    }

    private static bool Hash(string value) => value.Length == 64 && value.All(Uri.IsHexDigit);
    private static string LocalPath(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal)) throw new InvalidDataException("Use an absolute local path.");
        string full = Path.GetFullPath(path);
        for (string? part = full; part is not null; part = Path.GetDirectoryName(part))
        {
            try { if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("Reparse paths are not accepted."); }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
        return full;
    }
    private static string Classify(Exception error) => error switch
    {
        OperationCanceledException or TimeoutException => "deadline-or-cancellation",
        InvalidDataException or JsonException => "invalid-package-or-protocol",
        IOException => "io-or-cleanup-failure",
        _ => "checkpoint-failure"
    };
    private sealed record Manifest(int Schema, string Executable, string Sha256, int Protocol, string Backend, string SourceManifestSha256);
    private sealed class Receipt
    {
        public int Schema { get; } = 1;
        public required string Case { get; init; }
        public required string HostSha256 { get; init; }
        public required string SourceManifestSha256 { get; init; }
        public uint ProcessId { get; set; }
        public long CreationFileTime { get; set; }
        public bool HandshakeAccepted { get; set; }
        public bool CaptureStartAccepted { get; set; }
        public bool CaptureStopAccepted { get; set; }
        public long CapturePackets;
        public long CaptureSamples;
        public int? ActiveOutputCount { get; set; }
        public int? AlreadyMutedOutputCount { get; set; }
        public int? HardwareMuteOutputCount { get; set; }
        public bool StopAcknowledged { get; set; }
        public bool OriginalExited { get; set; }
        public uint? OriginalExitCode { get; set; }
        public bool CleanupSucceeded { get; set; }
        public bool CreationPending { get; set; }
        public bool RoutingMutationPossible { get; set; }
        public bool GuardPrepareAcknowledged { get; set; }
        public bool GuardCommitAcknowledged { get; set; }
        public bool AllOutputsMutedObserved { get; set; }
        public bool GuardRestoreConfirmed { get; set; }
        public bool BaselineMuteRestored { get; set; }
        public bool NoPendingJournal { get; set; }
        public uint? GuardianProcessId { get; set; }
        public bool GuardianCreated { get; set; }
        public long? GuardianCreationFileTime { get; set; }
        public bool GuardianOriginalExited { get; set; }
        public bool GuardianPreparationPending { get; set; }
        public uint? GuardianOriginalExitCode { get; set; }
        public bool CaptureStoppedByHostExit { get; set; }
        public bool CredentialAccessAttempted { get; set; }
        [JsonIgnore] public int CommittedCaptureWindow;
        public bool Accepted { get; set; }
        public string? Failure { get; set; }
        public string Scope => Case == "guarded-mute"
            ? "Actual production sibling guardian and continuous UI witness, capture Ready before endpoint mute, three-second committed capture count window, conditional restoration and original engine/guardian settlement. Hardware mute capability and Windows mute state observed only, not acoustic silence, non-silent signal preservation, codec encoding, receiver output, stereo, delay or crash acceptance. No RTSP, credentials, generated sound or PCM persistence."
            : "Owned host handshake, optional three-second system capture and read-only endpoint mute/capability counts, normal stop and original-process settlement only. Quiet capture may produce zero packets. No mute changes, codec encoding, receiver traffic, audible signal, stereo, live delay, crash or clean-machine acceptance. No PCM persisted.";
    }

    private sealed class UnavailableCredentials : ICredentialStore
    {
        public bool AccessAttempted { get; private set; }
        private InvalidOperationException Unexpected() { AccessAttempted = true; return new("This checkpoint cannot access receiver credentials."); }
        public Task<byte[]?> LoadAsync(ReceiverId receiver, CancellationToken token) => Task.FromException<byte[]?>(Unexpected());
        public Task SaveAsync(ReceiverId receiver, ReadOnlyMemory<byte> secret, CancellationToken token) => Task.FromException(Unexpected());
        public Task DeleteAsync(ReceiverId receiver, CancellationToken token) => Task.FromException(Unexpected());
    }
}
