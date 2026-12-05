using System.Collections.Immutable;
using System.Net;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using RoomFlow.Core;

namespace RoomFlow.AirPlay.Runtime;

[SupportedOSPlatform("windows")]
public sealed class NativeAudioHost : IAirPlayEngine, ISystemAudioCapture, ISystemAudioCaptureReadiness, IActiveReceiverSessions, IReceiverStreamTelemetry, IAsyncDisposable
{
    public static ReceiverId ControllerCredentialId { get; } = new("RoomFlow.ControllerIdentity.v1");
    private static readonly JsonSerializerOptions CredentialJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    private readonly IReceiverCatalog _catalog;
    private readonly ICredentialStore _credentials;
    private readonly IReceiverAuthorization? _authorization;
    private readonly OwnedNativeProcess? _owner;
    private string? _investigationDirectory;
    private readonly string? _investigationRoot;
    private SetupInvestigationReference? InvestigationReference()
    {
        if(_investigationDirectory is not {} directory)return null;
        try{return new(directory,Directory.EnumerateFiles(directory,"*.plist").Take(129).Count());}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){return new(directory,0);}
    }
    private void BeginInvestigation()
    {
        _investigationDirectory=null;
        if(_investigationRoot is null)return;
        try{string directory=Path.Combine(_investigationRoot,"setup-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(directory);_investigationDirectory=directory;}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){ }
    }
    private readonly object _startGate = new();
    private readonly SemaphoreSlim _stopGate = new(1);
    private readonly Dictionary<ReceiverId, uint> _logicalIds = [];
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly byte[] _pcm = new byte[4096];
    private int _buffered, _captureStarted, _stopping;
    private long _sentPosition, _delayGeneration;
    public System.Collections.Immutable.ImmutableArray<ReceiverId> ActiveReceivers => _logicalIds.Where(pair => _connection?.HasLogicalStates != true || _connection.LogicalState(pair.Value)?.Active == true).Select(pair => pair.Key).ToImmutableArray();
    private Task<NativeHostConnection>? _start;
    private NativeHostConnection? _connection;
    private readonly Func<Task>? _stopOwnerOverride;
    private readonly TimeSpan _prepareTimeout=TimeSpan.FromSeconds(45);
    // Two terminal2s member requests plus current control/data work, capture100ms,
    // event/clock joins and IPC margin. This is an ACK deadline, not a delay.
    private static readonly TimeSpan CleanupDeadline=TimeSpan.FromSeconds(12);
    private bool _protocolStopAttempted, _protocolStopAcknowledged, _processReaped, _stopped;
    public ReceiverStreamTelemetry? GetTelemetry(ReceiverId receiver)
    {
        if (!_logicalIds.TryGetValue(receiver,out uint logical) || _connection is null) return null;
        var clock = _connection.ClockState(logical);
        var state=_connection.LogicalState(logical);
        ReceiverCleanupTelemetry? cleanup=Stopping?new(state?.Cleanup?.Attempted,state?.Cleanup?.Acknowledged,state?.Cleanup?.ControlJoined,state?.Cleanup?.ClockStopped,_processReaped,_protocolStopAcknowledged):null;
        if(state is null)return clock.IsDefaultOrEmpty&&cleanup is null?null:new(false,0,0,false,0,0,0,0,0,0,0,clock,cleanup);
        return new(state.Active,state.Volume,state.AppliedMilliseconds,state.Settled,state.InputFrames,state.NonzeroSamples,state.Peak,state.EncodedUnits,state.SentUnits,state.SentBytes,state.Fault,clock,cleanup);
    }
    internal PairSetupProgress? PairSetupDiagnosticFor(long request) => _connection?.PairSetupDiagnosticFor(request);
    public PairSetupProgress? PairSetupDiagnostic => _connection?.PairSetupDiagnostic;
    public Task Ready => _ready.Task;
    public bool Stopping => Volatile.Read(ref _stopping) != 0;
    public EngineCapabilities Capabilities { get; }
    public OwnedNativeProcess Process => _owner ?? throw new RoomFlowException(ErrorCode.EngineUnavailable, Capabilities.Status);

    public NativeAudioHost(IReceiverCatalog catalog, ICredentialStore credentials, string applicationDirectory, IReceiverAuthorization? authorization = null)
    {
        _catalog = catalog; _credentials = credentials; _authorization = authorization;
        // Automatic negotiation dumps are disabled in the release build.
        _investigationRoot=null;
        try
        {
            string path = Path.Combine(applicationDirectory, "roomflow-host-manifest.json");
            if (new FileInfo(path).Length is <= 0 or > 8192) throw new InvalidDataException();
            var manifest = JsonSerializer.Deserialize<HostManifest>(File.ReadAllBytes(path)) ?? throw new InvalidDataException();
            if (manifest.Schema != 1 || manifest.Protocol != 1 || manifest.Backend != "mf-aac" || manifest.Executable != "roomflow-host.exe" ||
                manifest.Sha256 is not { Length: 64 } || !manifest.Sha256.All(Uri.IsHexDigit) ||
                manifest.SourceManifestSha256 is not { Length: 64 } || !manifest.SourceManifestSha256.All(Uri.IsHexDigit) ||
                !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348)) throw new InvalidDataException();
            _owner = new(Path.Combine(applicationDirectory, manifest.Executable), manifest.Sha256, true);
            Capabilities = new(true, true, true, true, "Bundled Media Foundation host. Actual receiver support is checked when Start is requested.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            Capabilities = new(false, false, false, false, "The bundled audio host is missing or invalid. Build the complete local app package.");
        }
    }

    // Exercises the actual shared capture/engine cleanup path with memory-only
    // protocol IO. Production construction always supplies an original owner.
    internal NativeAudioHost(IReceiverCatalog catalog, ICredentialStore credentials, NativeHostConnection connection, Func<Task> stopOwner, TimeSpan? prepareTimeout=null,string? investigationRoot=null)
    {
        _catalog = catalog; _credentials = credentials; _connection = connection; _stopOwnerOverride = stopOwner;
        _investigationRoot=investigationRoot;
        _start = Task.FromResult(connection);
        if(prepareTimeout is {} timeout){if(timeout<=TimeSpan.Zero||timeout>TimeSpan.FromSeconds(45))throw new ArgumentOutOfRangeException(nameof(prepareTimeout));_prepareTimeout=timeout;}
        Capabilities = new(true, true, true, true, "Synthetic lifecycle test only.");
    }

    public async Task<OwnedNativeProcess> EnsureStartedAsync(CancellationToken cancellationToken)
    {
        _ = await ConnectionAsync(cancellationToken).ConfigureAwait(false); return Process;
    }
    private Task<NativeHostConnection> ConnectionAsync(CancellationToken cancellationToken)
    {
        lock (_startGate)
        {
            if (Stopping) throw new OperationCanceledException("The audio session is stopping.");
            _start ??= StartAsync();
            return _start.WaitAsync(cancellationToken);
        }
    }
    private async Task<NativeHostConnection> StartAsync()
    {
        var stage=PreparationStage.HostLaunch;
        try
        {
        await Task.Run(Process.Start).ConfigureAwait(false);
        if (Stopping) throw new OperationCanceledException("The audio session is stopping.");
        var connection = new NativeHostConnection(Process.Input, Process.Output);
        _connection = connection;
        stage=PreparationStage.HostHandshake;
        await connection.Hello.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        return connection;
        }
        catch(Exception error){throw PreparationFailures.Wrap(error,stage,ErrorCode.EngineUnavailable);}
    }

    public Task PairAsync(ReceiverId receiver, CancellationToken cancellationToken) => _authorization is null
        ? Task.FromException(new RoomFlowException(ErrorCode.PairingRequired, "Use Authorize in the app before playback. Existing stereo pairing will be preserved."))
        : _authorization.AuthorizeAsync(receiver, cancellationToken);
    internal Task<NativeHostConnection> AuthorizationConnectionAsync(CancellationToken cancellationToken) => ConnectionAsync(cancellationToken);

    public async Task PrepareGroupAsync(SessionRequest request, AudioFormat format, CancellationToken cancellationToken)
    {
        _investigationDirectory=null;
        var stage=PreparationStage.RequestValidation;
        int storedMembers=0,sessionMembers=0;
        try
        {
        if (format.SampleRate != 44100 || format.SampleType != AudioSampleType.Pcm16 || format.ByteOrder != AudioByteOrder.LittleEndian ||
            !format.ChannelOrder.SequenceEqual(NativeHostConnection.Format.ChannelOrder)) throw new RoomFlowException(ErrorCode.SessionFailed, "The host requires 44.1 kHz stereo PCM16.");
        if (request.Receivers.Length > 16) throw new RoomFlowException(ErrorCode.UnsupportedReceiver, "Select at most sixteen logical rooms.");
        var resolved = _catalog.ResolveSelection(request.Receivers.Select(r => r.Id));
        StoredController? controller = null;
        try
        {
            List<object> groups = [];
            bool persistent = false;
            for (int i = 0; i < resolved.Length; i++)
            {
                var room = resolved[i]; List<object> members = [];
                foreach (var physical in room.Members)
                {
                    ulong advertisedFeatures=ReceiverAudioPolicy.RequireBufferedPtp(physical);
                    var decision = ReceiverAuthenticationPolicy.Select(physical);
                    if (decision.Mode == ReceiverAuthorizationMode.Blocked) throw new RoomFlowException(ErrorCode.PairingRequired, decision.Message);
                    stage=PreparationStage.ReceiverCredentials;
                    byte[]? saved = await _credentials.LoadAsync(physical.Id, cancellationToken).ConfigureAwait(false);
                    object authentication;
                    if (saved is not null)
                    {
                        StoredPeer peer;
                        try { peer = JsonSerializer.Deserialize<StoredPeer>(saved, CredentialJson) ?? throw new JsonException(); }
                        catch (JsonException error) { throw new RoomFlowException(ErrorCode.PairingRequired, "Saved receiver authorization is invalid. It was not replaced with session authorization.",error); }
                        finally { CryptographicOperations.ZeroMemory(saved); }
                        if (peer.Ltpk is not { Length: 32 } || peer.Ltpk.All(value => value == 0) || string.IsNullOrWhiteSpace(peer.PeerId))
                            throw new RoomFlowException(ErrorCode.PairingRequired, "The saved receiver authorization is invalid.");
                        storedMembers++;
                        authentication = new { mode = "persistent", peer_id = peer.PeerId, ltpk = peer.Ltpk.Select(value => (int)value).ToArray() }; persistent = true;
                    }
                    else if (decision.Mode == ReceiverAuthorizationMode.EncryptedSession)
                    {
                        sessionMembers++;
                        authentication = new { mode = "session", features = decision.Features, status_flags = decision.StatusFlags,
                            password_required = decision.PasswordRequired, access_control = decision.AccessControl, access_type = decision.AccessType };
                    }
                    else throw new RoomFlowException(ErrorCode.PairingRequired, "This TV requires saved PIN authorization. Use Set up receiver PIN for that TV.");
                    members.Add(new { address = Address(physical), device_id = physical.Id.Value, authentication, advertised_features = advertisedFeatures });
                }
                uint id = checked((uint)i + 1); _logicalIds.Add(room.Logical.Id, id);
                groups.Add(new { id, group_uuid = Guid.NewGuid().ToString("D"), members, volume = request.Receivers[i].Volume.RequestedEffective, delay_ms = request.Receivers[i].Delay.Milliseconds });
            }
            stage=PreparationStage.ControllerCredentials;
            if (persistent) controller = await LoadAsync<StoredController>(ControllerCredentialId, cancellationToken).ConfigureAwait(false);
            else
            {
                byte[] mac = RandomNumberGenerator.GetBytes(6); mac[0] = (byte)((mac[0] & 0xFC) | 0x02);
                controller = new(string.Join(':', mac.Select(value => value.ToString("X2", System.Globalization.CultureInfo.InvariantCulture))), Guid.NewGuid().ToString("D"), RandomNumberGenerator.GetBytes(32));
            }
            if (controller.SigningSeed is not { Length: 32 } || controller.SigningSeed.All(value => value == 0) || string.IsNullOrWhiteSpace(controller.PairingId) || string.IsNullOrWhiteSpace(controller.ControllerId))
                throw new RoomFlowException(ErrorCode.PairingRequired, "The saved controller authorization is invalid.");
            _catalog.EnsureCurrentSelection(resolved, PreparationCheckpoint.BeforeHostConnect);
            stage=PreparationStage.HostHandshake;
            var connection = await ConnectionAsync(cancellationToken).ConfigureAwait(false);
            _catalog.EnsureCurrentSelection(resolved, PreparationCheckpoint.AfterHostConnect);
            connection.ExpectLogicalIds(_logicalIds.Values, resolved.ToDictionary(room => _logicalIds[room.Logical.Id], room => room.Members.Length));
            int[] signingSeed = controller.SigningSeed.Select(value => (int)value).ToArray();
            stage=PreparationStage.ReceiverPrepare;
            BeginInvestigation();
            try { await connection.CallPrepareAsync(new { op = "prepare", controller = controller.ControllerId, pairing_id = controller.PairingId, signing_seed = signingSeed, groups, investigation_directory=_investigationDirectory }, cancellationToken, _prepareTimeout).ConfigureAwait(false); }
            finally { Array.Clear(signingSeed); }
            _catalog.EnsureCurrentSelection(resolved, PreparationCheckpoint.AfterReceiverPrepare);
        }
        finally { if (controller?.SigningSeed is not null) CryptographicOperations.ZeroMemory(controller.SigningSeed); }
        }
        catch(Exception error) when(error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            var wrapped=PreparationFailures.Wrap(error,stage);
            throw new RoomFlowException(wrapped.Code,wrapped.Message,wrapped){PreparationCheckpoint=wrapped.PreparationCheckpoint,TargetChange=wrapped.TargetChange,Preparation=wrapped.Preparation! with{StoredAuthorizationMembers=storedMembers,SessionAuthorizationMembers=sessionMembers,SetupInvestigation=InvestigationReference()}};
        }
    }

    public async Task SendAudioAsync(AudioFrame frame, CancellationToken cancellationToken)
    {
        var connection = await ConnectionAsync(cancellationToken).ConfigureAwait(false);
        byte[] bytes = frame.Data.ToArray(); int offset = 0;
        try
        {
            while (offset < bytes.Length)
            {
                int count = Math.Min(_pcm.Length - _buffered, bytes.Length - offset);
                bytes.AsSpan(offset, count).CopyTo(_pcm.AsSpan(_buffered)); _buffered += count; offset += count;
                if (_buffered == _pcm.Length)
                {
                    await connection.SendPcmAsync(_sentPosition, _pcm, cancellationToken).ConfigureAwait(false);
                    _sentPosition = checked(_sentPosition + 1024); _buffered = 0;
                }
            }
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
    public async IAsyncEnumerable<AudioFrame> StartAsync(string endpointId, AudioFormat format, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (endpointId != "roomflow:process-loopback" || format.SampleRate != 44100 || format.SampleType != AudioSampleType.Pcm16 ||
            format.ByteOrder != AudioByteOrder.LittleEndian || !format.ChannelOrder.SequenceEqual(NativeHostConnection.Format.ChannelOrder))
            throw new RoomFlowException(ErrorCode.CaptureFailed, "Invalid process-loopback capture request.");
        NativeHostConnection connection = await BeginCaptureAsync(cancellationToken).ConfigureAwait(false);
        await foreach (var frame in connection.Frames(cancellationToken).ConfigureAwait(false)) yield return frame;
    }
    private async Task<NativeHostConnection> BeginCaptureAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (Interlocked.Exchange(ref _captureStarted, 1) != 0) throw new InvalidOperationException("Capture is single use.");
            var connection = await ConnectionAsync(cancellationToken).ConfigureAwait(false);
            connection.EnableCapture();
            await connection.CallAsync(new { op = "capture_start" }, cancellationToken, TimeSpan.FromSeconds(8)).ConfigureAwait(false);
            _ready.TrySetResult(); return connection;
        }
        catch (Exception error) { _ready.TrySetException(error); throw; }
    }
    public async Task<int> SetVolumeAsync(ReceiverId receiver, int requestedEffective, CancellationToken cancellationToken)
    {
        if (requestedEffective is < 0 or > 100 || !_logicalIds.TryGetValue(receiver, out uint logical)) throw new RoomFlowException(ErrorCode.SessionFailed, "The receiver has no active host session.");
        var connection = await ConnectionAsync(cancellationToken).ConfigureAwait(false);
        // ACK means accepted by the worker. Confirm only its post-RTSP status.
        await connection.CallAsync(new { op = "volume", logical, percent = requestedEffective }, CancellationToken.None).ConfigureAwait(false);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); deadline.CancelAfter(CleanupDeadline);
        while (true)
        {
            var state = connection.LogicalState(logical);
            if (state is { Active: false }) throw new RoomFlowException(ErrorCode.EngineExited, "This room disconnected. Other rooms continue without reconnecting it.");
            if (state?.Volume == requestedEffective) return requestedEffective;
            await Task.Delay(25, deadline.Token).ConfigureAwait(false);
        }
    }
    public async Task<DelayState> SetReceiverDelayAsync(ReceiverId receiver, ReceiverDelay requested, CancellationToken cancellationToken = default)
    {
        if (!_logicalIds.TryGetValue(receiver, out uint logical)) throw new RoomFlowException(ErrorCode.SessionFailed, "The receiver has no active host session.");
        cancellationToken.ThrowIfCancellationRequested();
        var connection = await ConnectionAsync(CancellationToken.None).ConfigureAwait(false);
        long generation = Interlocked.Increment(ref _delayGeneration);
        await connection.CallAsync(new { op = "delay", logical, milliseconds = requested.Milliseconds, generation, cancel = false }, CancellationToken.None).ConfigureAwait(false);
        try
        {
            while (true)
            {
                if (connection.Completion.IsCompleted) await connection.Completion.ConfigureAwait(false);
                var state = connection.LogicalState(logical);
                if (state is { Active: false }) return new(receiver, requested, new(state.AppliedMilliseconds), DelayTransitionState.Failed,
                    new(ErrorCode.EngineExited, "This room disconnected. Other rooms continue without reconnecting it."));
                if (state is not null && state.Generation > generation) return new(receiver, requested, new(state.AppliedMilliseconds), DelayTransitionState.Cancelled);
                if (state?.Generation == generation && state.Settled) return new(receiver, requested, new(state.AppliedMilliseconds), DelayTransitionState.Applied);
                await Task.Delay(25, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Cancel only this generation's transition. Never cancel a partial
            // pipe exchange or stop the audio session for a slider supersession.
            await connection.CallAsync(new { op = "delay", logical, milliseconds = requested.Milliseconds, generation, cancel = true }, CancellationToken.None).ConfigureAwait(false);
            var state = connection.LogicalState(logical);
            return new(receiver, requested, state is null ? null : new(state.AppliedMilliseconds), DelayTransitionState.Cancelled);
        }
    }
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _stopGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (_stopped) return;
            Interlocked.Exchange(ref _stopping, 1);
            if (_connection is not null && !_protocolStopAttempted)
            {
                _protocolStopAttempted = true;
                _connection.BeginStopping();
                try { await _connection.CallAsync(new { op = "stop" }, CancellationToken.None, CleanupDeadline).ConfigureAwait(false);_protocolStopAcknowledged=true; }
                catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException or RoomFlowException) { }
            }
            if (_owner is not null) await _owner.StopAsync(CleanupDeadline).ConfigureAwait(false);
            if (_stopOwnerOverride is not null) await _stopOwnerOverride().ConfigureAwait(false);
            _processReaped=true;
            CryptographicOperations.ZeroMemory(_pcm); _buffered = 0;
            _stopped = true;
        }
        finally { _stopGate.Release(); }
    }
    public async ValueTask DisposeAsync() => await StopAsync(CancellationToken.None).ConfigureAwait(false);

    private async Task<T> LoadAsync<T>(ReceiverId id, CancellationToken cancellationToken) where T : class
    {
        byte[] bytes = await _credentials.LoadAsync(id, cancellationToken).ConfigureAwait(false) ??
            throw new RoomFlowException(ErrorCode.PairingRequired, "Receiver authorization is required before playback.");
        try { return JsonSerializer.Deserialize<T>(bytes, CredentialJson) ?? throw new JsonException(); }
        catch (JsonException error) { throw new RoomFlowException(ErrorCode.PairingRequired, "Saved receiver authorization is invalid.",error); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
    internal static string Address(ReceiverDescriptor receiver)
    {
        if (!receiver.Ports.TryGetValue("_airplay._tcp.local.", out ushort port) || port == 0) throw new RoomFlowException(ErrorCode.UnsupportedReceiver, "The receiver has no unambiguous AirPlay control port.");
        var address = receiver.Addresses.Select(a => IPAddress.TryParse(a, out var ip) ? ip : null).Where(a => a is not null &&
            !IPAddress.IsLoopback(a) && !a.Equals(IPAddress.Any) && !a.Equals(IPAddress.IPv6Any) && !a.IsIPv6Multicast)
            .OrderBy(a => a!.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 0 : 1).FirstOrDefault();
        if (address is null) throw new RoomFlowException(ErrorCode.UnsupportedReceiver, "The receiver has no usable advertised address.");
        return new IPEndPoint(address, port).ToString();
    }
    public sealed record StoredController(string ControllerId, string PairingId, byte[] SigningSeed);
    public sealed record StoredPeer(string PeerId, byte[] Ltpk);
    private sealed record HostManifest(int Schema, string Executable, string Sha256, int Protocol, string Backend, string SourceManifestSha256);
}
