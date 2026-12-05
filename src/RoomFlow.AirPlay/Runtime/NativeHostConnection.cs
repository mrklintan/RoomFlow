using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Channels;
using RoomFlow.Core;

namespace RoomFlow.AirPlay.Runtime;

// Stream-only protocol implementation; memory streams exercise the actual caller
// and decoder without starting a native process. The process owner owns streams.
public sealed class NativeHostConnection
{
    public static AudioFormat Format { get; } = new(44100, AudioSampleType.Pcm16, AudioByteOrder.LittleEndian, [AudioChannel.Left, AudioChannel.Right]);
    private readonly Stream _input, _output;
    private readonly SemaphoreSlim _serial = new(1);
    private readonly Channel<AudioFrame> _capture = Channel.CreateBounded<AudioFrame>(new BoundedChannelOptions(32)
    { SingleReader = true, SingleWriter = true, AllowSynchronousContinuations = false });
    private readonly TaskCompletionSource _hello = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Pending? _pending;
    private long _nextId, _captureSequence, _capturePosition;
    private RoomFlowException? _terminalFailure;
    private int _stopping, _captureActive, _captureEverEnabled;
    private bool _helloSeen;
    private readonly object _stateGate = new();
    private Dictionary<uint, HostLogicalState> _logicalStates = [];
    private long _stateSequence;
    private Dictionary<uint, ImmutableArray<MemberClockTelemetry>> _clock = [];
    private Dictionary<uint,int>? _expectedMemberCounts;
    private bool _clockReceived;
    private PairSetupProgress? _pairSetup;
    private long _pairSetupRequest;
    private int _pairPinReached;
    public PairSetupProgress? PairSetupDiagnosticFor(long request) { lock(_stateGate) return _pairSetupRequest==request && _pairSetup is {} value ? value with { PinRequestReachedApp=Volatile.Read(ref _pairPinReached)!=0 } : null; }
    public PairSetupProgress? PairSetupDiagnostic { get { lock (_stateGate) return _pairSetup is {} value ? value with { PinRequestReachedApp = Volatile.Read(ref _pairPinReached) !=0 } : null; } }
    private HashSet<uint>? _expectedLogicalIds;
    public void ExpectLogicalIds(IEnumerable<uint> logicalIds, IReadOnlyDictionary<uint,int>? memberCounts = null)
    {
        lock (_stateGate)
        {
            if (_expectedLogicalIds is not null) throw new InvalidOperationException("The logical session inventory is single use.");
            var ids = logicalIds.ToArray();
            if (ids.Length is < 1 or > 16 || ids.Any(id => id == 0) || ids.Distinct().Count() != ids.Length) throw new ArgumentException("Invalid logical session inventory.");
            if (memberCounts is not null && (!ids.ToHashSet().SetEquals(memberCounts.Keys) || memberCounts.Values.Any(count => count is <1 or >2))) throw new ArgumentException("Invalid physical member counts.");
            _expectedLogicalIds = ids.ToHashSet(); _expectedMemberCounts = memberCounts?.ToDictionary();
        }
    }
    public ImmutableArray<MemberClockTelemetry> ClockState(uint logical) { lock (_stateGate) return _clock.GetValueOrDefault(logical); }
    public HostLogicalState? LogicalState(uint logical) { lock (_stateGate) return _logicalStates.GetValueOrDefault(logical); }
    public IReadOnlyList<uint> ActiveLogicalIds { get { lock (_stateGate) return _logicalStates.Values.Where(state => state.Active).Select(state => state.Logical).ToArray(); } }
    public bool HasLogicalStates { get { lock (_stateGate) return _stateSequence != 0; } }
    public Task Hello => _hello.Task;
    public Task Completion => _completion.Task;
    public NativeHostConnection(Stream input, Stream output)
    {
        _input = input; _output = output;
        _ = Task.Run(ReadLoopAsync);
    }
    public void EnableCapture() { Volatile.Write(ref _captureEverEnabled, 1); Volatile.Write(ref _captureActive, 1); }
    public void DisableCapture() => Volatile.Write(ref _captureActive, 0);
    public void BeginStopping() { Volatile.Write(ref _stopping, 1); DisableCapture(); }
    public async IAsyncEnumerable<AudioFrame> Frames([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var frame in _capture.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false)) yield return frame;
    }
    public Task CallAsync(object command, CancellationToken cancellationToken, TimeSpan? timeout = null) =>
        ExchangeAsync(command, null, cancellationToken, timeout ?? TimeSpan.FromSeconds(5));
    public Task CallPrepareAsync(object command, CancellationToken token, TimeSpan timeout) => ExchangeAsync(command, null, token, timeout, preparing: true);
    public Task<HostPeerAuthorization> PairAsync(object command, Func<CancellationToken, Task<string?>> requestPin, CancellationToken cancellationToken) => PairCoreAsync(command,requestPin,cancellationToken,null);
    internal Task<HostPeerAuthorization> PairAsync(object command, Func<CancellationToken, Task<string?>> requestPin, CancellationToken cancellationToken, Action<long> requestIssued) => PairCoreAsync(command,requestPin,cancellationToken,requestIssued);
    private async Task<HostPeerAuthorization> PairCoreAsync(object command, Func<CancellationToken, Task<string?>> requestPin, CancellationToken cancellationToken, Action<long>? requestIssued)
    {
        bool cancelled = false;
        try
        {
            return await ExchangeAsync(command, null, cancellationToken, TimeSpan.FromSeconds(120), async token =>
            {
                string? pin = await requestPin(token).ConfigureAwait(false);
                if (pin is null) cancelled = true;
                return pin;
            },requestIssued:requestIssued).ConfigureAwait(false) ?? throw new InvalidDataException("The receiver authorization response is missing.");
        }
        catch (RoomFlowException) when (cancelled) { throw new OperationCanceledException("Receiver authorization was cancelled.", cancellationToken); }
    }
    public Task SendPcmAsync(long samplePosition, ReadOnlyMemory<byte> pcm, CancellationToken cancellationToken)
    {
        if (samplePosition < 0 || pcm.Length != 4096) throw new ArgumentException("A host submission must be one continuous 1024-frame stereo block.");
        return ExchangeAsync(null, new(samplePosition, pcm), cancellationToken, TimeSpan.FromSeconds(3));
    }
    private async Task<HostPeerAuthorization?> ExchangeAsync(object? command, PcmSubmission? pcm, CancellationToken cancellationToken, TimeSpan timeout,
        Func<CancellationToken, Task<string?>>? requestPin = null, bool preparing = false, Action<long>? requestIssued = null)
    {
        await _serial.WaitAsync(cancellationToken).ConfigureAwait(false);
        byte[]? payload = null;
        try
        {
            if (Volatile.Read(ref _terminalFailure) is {} terminalFailure) throw terminalFailure;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(timeout);
            await Hello.WaitAsync(deadline.Token).ConfigureAwait(false);
            long id = checked(++_nextId);
            var pending = new Pending(id, requestPin, deadline.Token) { Preparing = preparing };
            if(requestPin is not null){lock(_stateGate){_pairSetup=null;_pairSetupRequest=0;}Interlocked.Exchange(ref _pairPinReached,0);}
            Volatile.Write(ref _pending, pending);
            if (Volatile.Read(ref _terminalFailure) is {} pendingFailure) throw pendingFailure;
            requestIssued?.Invoke(id);
            byte kind;
            if (pcm is null) { kind = 0; payload = JsonSerializer.SerializeToUtf8Bytes(new { id, command }); }
            else
            {
                kind = 1; payload = new byte[4112];
                BinaryPrimitives.WriteInt64LittleEndian(payload, id);
                BinaryPrimitives.WriteInt64LittleEndian(payload.AsSpan(8), pcm.Position);
                pcm.Bytes.CopyTo(payload.AsMemory(16));
            }
            await HostFrame.WriteAsync(_input, kind, payload, deadline.Token).ConfigureAwait(false);
            pending.Written.TrySetResult();
            await pending.Result.Task.WaitAsync(deadline.Token).ConfigureAwait(false);
            return pending.Peer;
        }
        catch (RoomFlowException error) when (error.Code == ErrorCode.SessionFailed && Volatile.Read(ref _pending)?.Result.Task.IsFaulted == true && Volatile.Read(ref _terminalFailure) is null)
        { throw; }
        catch (Exception error)
        {
            // Even cancelled transfers may have consumed a partial frame. This
            // connection is permanently failed, never retried with another id.
            var failure=Volatile.Read(ref _pending) is {Preparing:true} pending && !(error is OperationCanceledException && cancellationToken.IsCancellationRequested) ? PreparationFailureFor(error,pending) : error;
            Fail(failure);
            if(ReferenceEquals(failure,error))throw;
            throw failure;
        }
        finally
        {
            Volatile.Write(ref _pending, null);
            if (payload is not null) CryptographicOperations.ZeroMemory(payload);
            _serial.Release();
        }
    }
    private async Task ReadLoopAsync()
    {
        try
        {
            while (true)
            {
                var (kind, bytes) = await HostFrame.ReadAsync(_output, CancellationToken.None).ConfigureAwait(false);
                if (kind == 3)
                {
                    if (_helloSeen) throw new InvalidDataException("Duplicate audio host hello.");
                    using var hello = Parse(bytes, ["protocol", "pcmRate", "channels", "bits", "codec", "runtimeQualified"]);
                    var root = hello.RootElement;
                    if (root.GetProperty("protocol").GetInt32() != 1 || root.GetProperty("pcmRate").GetInt32() != 44100 ||
                        root.GetProperty("channels").GetInt32() != 2 || root.GetProperty("bits").GetInt32() != 16 ||
                        root.GetProperty("codec").GetString() != "mf-aac" || root.GetProperty("runtimeQualified").GetBoolean())
                        throw new InvalidDataException("Incompatible audio host protocol.");
                    _helloSeen = true; _hello.TrySetResult(); continue;
                }
                if (!_helloSeen) throw new InvalidDataException("The audio host did not send its hello first.");
                if (kind == 2) { ReceiveCapture(bytes); continue; }
                if (kind == 4) { await SupplyPinAsync(bytes).ConfigureAwait(false); continue; }
                if (kind == 5) { ReceivePeer(bytes); continue; }
                if (kind == 6) { ReceiveStates(bytes); continue; }
                if (kind == 8) { ReceiveClock(bytes); continue; }
                if (kind == 9) { ReceivePairSetupDiagnostic(bytes); continue; }
                if (kind == 10) { ReceivePreparationDiagnostic(bytes); continue; }
                if (kind == 7)
                {
                    using var terminal = Parse(bytes, ["error"]);
                    var failure = terminal.RootElement.GetProperty("error").GetString() switch
                    {
                        "host-output-timeout" => new RoomFlowException(ErrorCode.AudioHostOutputTimeout, "The audio host output queue stayed full."),
                        "capture-worker-failed" => new RoomFlowException(ErrorCode.CaptureFailed, "The Windows audio capture worker stopped."),
                        "engine-terminal-failure" => new RoomFlowException(ErrorCode.EngineExited, "The audio path stopped. Last signal, encoder and transport measurements are retained."),
                        _ => throw new InvalidDataException("Invalid terminal error.")
                    };
                    Fail(failure);
                    return;
                }
                if (kind != 0) throw new InvalidDataException("Unknown audio host message.");
                using var response = Parse(bytes, ["id", "ok", "error"]);
                var reply = response.RootElement;
                Pending pending = Volatile.Read(ref _pending) ?? throw new InvalidDataException("Unexpected host response.");
                if (reply.GetProperty("id").GetInt64() != pending.Id) throw new InvalidDataException("The host response does not match its request.");
                bool ok = reply.GetProperty("ok").GetBoolean();
                var error = reply.GetProperty("error");
                if (ok && error.ValueKind == JsonValueKind.Null)
                {
                    if (pending.RequestPin is not null && pending.Peer is null) throw new InvalidDataException("Authorization completed without verified peer credentials.");
                    if (!pending.Result.TrySetResult()) throw new InvalidDataException("Duplicate host response.");
                }
                else if (!ok && error.ValueKind == JsonValueKind.String && ErrorCodeFor(error.GetString()) is ErrorCode code)
                    pending.Result.TrySetException(PrepareReplyFailure(pending,code,error.GetString(),error.GetString() switch { "receiver-audio-unsupported" => "This receiver does not support the verified buffered audio and PTP timing route. Playback has not started.", "receiver-access-denied" => "The receiver denied access. No alternate authentication or access-setting change was attempted.", "receiver-clock-unqualified" => "The receiver clock did not qualify. Playback has not started.", "encoder-prepare-failed" => "The Media Foundation encoder could not prepare. Playback has not started.", "pairing-failed" => PairSetupFailureText(), _ => "The audio host could not complete the operation. Stop and check the receiver or Windows audio output." }));
                else throw new InvalidDataException("Invalid audio host result shape.");
            }
        }
        catch (Exception error)
        {
            if (Volatile.Read(ref _stopping) != 0 && error is EndOfStreamException or ObjectDisposedException)
            { Volatile.Read(ref _pending)?.Result.TrySetException(new EndOfStreamException("The host ended before its pending reply.")); _capture.Writer.TryComplete(); _completion.TrySetResult(); }
            else Fail(error);
        }
    }
    private static RoomFlowException PrepareReplyFailure(Pending pending,ErrorCode code,string? nativeCode,string message)
    {
        if(!pending.Preparing)return new(code,message);
        var observed=pending.NativePreparation??new(PreparationStage.ReceiverPrepare,PreparationFailureKind.Unknown);
        if (observed.Stage==PreparationStage.ReceiverInfo && nativeCode=="engine-prepare-failed") code=ErrorCode.SessionFailed;
        var outcome=observed.Outcome!=PreparationFailureKind.Unknown?observed.Outcome:nativeCode switch{"receiver-access-denied"=>PreparationFailureKind.Denied,"receiver-clock-unqualified"=>PreparationFailureKind.ClockUnqualified,"encoder-prepare-failed"=>PreparationFailureKind.Codec,_=>PreparationFailureKind.Other};
        return new(code,nativeCode=="engine-prepare-failed"?PreparationFailures.UserMessage(observed.Stage):message){Preparation=observed with{Outcome=outcome}};
    }
    private static RoomFlowException PreparationFailureFor(Exception error,Pending pending)
    {
        if(error is RoomFlowException {Preparation:not null} known)return known;
        var observed=pending.NativePreparation;
        var wrapped=PreparationFailures.Wrap(error,observed?.Stage??PreparationStage.ReceiverPrepare,ErrorCode.EngineExited);
        return observed is null?wrapped:new(wrapped.Code,wrapped.Message,error){Preparation=observed with{Outcome=observed.Outcome==PreparationFailureKind.Unknown?wrapped.Preparation!.Outcome:observed.Outcome,Causes=PreparationFailures.Causes(error)}};
    }
    private void ReceivePreparationDiagnostic(byte[] bytes)
    {
        using var document=Parse(bytes,["id","sequence","stage","logical","member","outcome","http_status","tlv_error","framing_issue","response_protocol","response_framing","cseq_present","audio_route"]);var root=document.RootElement;
        Pending pending=Volatile.Read(ref _pending)??throw new InvalidDataException("Unrequested preparation state.");
        int sequence=root.GetProperty("sequence").GetInt32(),stage=root.GetProperty("stage").GetInt32(),logical=root.GetProperty("logical").GetInt32(),member=root.GetProperty("member").GetInt32(),outcome=root.GetProperty("outcome").GetInt32(),framing=root.GetProperty("framing_issue").GetInt32();
        int? status=root.GetProperty("http_status").ValueKind==JsonValueKind.Null?null:root.GetProperty("http_status").GetInt32();int? tlv=root.GetProperty("tlv_error").ValueKind==JsonValueKind.Null?null:root.GetProperty("tlv_error").GetInt32();
        int route=root.GetProperty("audio_route").GetInt32();
        int protocol=root.GetProperty("response_protocol").GetInt32(),framingMode=root.GetProperty("response_framing").GetInt32();bool cseq=root.GetProperty("cseq_present").GetBoolean();
        if(route is <0 or >14 || route>=6&&(stage!=17||outcome==0) || !pending.Preparing || pending.Result.Task.IsCompleted || root.GetProperty("id").GetInt64()!=pending.Id || sequence!=pending.PreparationSequence || sequence>=512 || pending.NativePreparation?.Outcome is >PreparationFailureKind.Unknown || stage is <13 or >31 or 29 or 30 || logical is <0 or >16 || member is <0 or >2 || logical==0&&member!=0 || outcome is <0 or >12 || framing is <0 or >17 || protocol is <0 or >3 || framingMode is <0 or >4 || status is <100 or >599 || tlv is <0 or >255 || outcome==0&&(status.HasValue||tlv.HasValue||framing!=0||protocol!=0||framingMode!=0||cseq))throw new InvalidDataException("Invalid preparation scalar state.");
        lock(_stateGate){if(_expectedLogicalIds is null || logical>0&&!_expectedLogicalIds.Contains((uint)logical) || member>0&&_expectedMemberCounts is not null&&member>_expectedMemberCounts[(uint)logical])throw new InvalidDataException("Invalid preparation member ordinal.");}
        pending.PreparationSequence++;
        pending.NativePreparation=new((PreparationStage)stage,(PreparationFailureKind)outcome,LogicalOrdinal:logical,MemberOrdinal:member,HttpStatus:status,TlvError:tlv,FramingIssue:(PairSetupFramingIssue)framing,ResponseProtocol:(HttpResponseProtocol)protocol,ResponseFraming:(HttpResponseFraming)framingMode,ResponseCSeqPresent:cseq,AudioRoute:(ReceiverAudioRoute)route);
    }
    private async Task SupplyPinAsync(byte[] bytes)
    {
        using var challenge = Parse(bytes, ["id", "state"]);
        Pending pending = Volatile.Read(ref _pending) ?? throw new InvalidDataException("Unrequested receiver PIN challenge.");
        if (pending.RequestPin is null || pending.PinRequested || pending.Id != challenge.RootElement.GetProperty("id").GetInt64() ||
            challenge.RootElement.GetProperty("state").GetString() != "pin-required") throw new InvalidDataException("Invalid receiver PIN challenge.");
        pending.PinRequested = true; Interlocked.Exchange(ref _pairPinReached,1);
        await pending.Written.Task.WaitAsync(pending.Cancellation).ConfigureAwait(false);
        string? pin = await pending.RequestPin(pending.Cancellation).ConfigureAwait(false);
        pending.Cancellation.ThrowIfCancellationRequested();
        if (!ReferenceEquals(Volatile.Read(ref _pending), pending)) throw new InvalidDataException("The PIN challenge no longer belongs to this authorization.");
        if (pin is not null && (pin.Length > 16 || pin.Any(c => !char.IsAsciiDigit(c) && c != '-') || pin.Count(char.IsAsciiDigit) is < 4 or > 8))
            throw new RoomFlowException(ErrorCode.PairingRejected, "Enter the numeric PIN or setup code shown by the receiver.");
        byte[] reply = JsonSerializer.SerializeToUtf8Bytes(new { id = pending.Id, pin });
        try { await HostFrame.WriteAsync(_input, 4, reply, pending.Cancellation).ConfigureAwait(false); }
        finally { CryptographicOperations.ZeroMemory(reply); }
    }
    private void ReceivePeer(byte[] bytes)
    {
        using var document = Parse(bytes, ["id", "peer_id", "ltpk"]);
        Pending pending = Volatile.Read(ref _pending) ?? throw new InvalidDataException("Unrequested receiver authorization.");
        var root = document.RootElement;
        string? peer = root.GetProperty("peer_id").GetString();
        var key = root.GetProperty("ltpk");
        if (pending.RequestPin is null || !pending.PinRequested || pending.Peer is not null || root.GetProperty("id").GetInt64() != pending.Id ||
            string.IsNullOrWhiteSpace(peer) || peer.Length > 256 || peer.Any(c => c < 0x20 || c > 0x7e) || key.ValueKind != JsonValueKind.Array || key.GetArrayLength() != 32)
            throw new InvalidDataException("Invalid verified receiver authorization.");
        byte[] ltpk = key.EnumerateArray().Select(v => v.GetByte()).ToArray();
        if (ltpk.All(b => b == 0)) throw new InvalidDataException("Invalid verified receiver key.");
        pending.Peer = new(peer, ltpk);
    }
    private string PairSetupFailureText()
    {
        var progress=PairSetupDiagnostic;
        if(progress is null)return "Receiver PIN setup failed. Windows audio was not changed.";
        if(progress.Stage<PairSetupStage.PinEntry)return "Receiver PIN setup could not finish before PIN entry. Windows audio was not changed.";
        if(progress.Outcome is PairSetupOutcome.TlvRejected or PairSetupOutcome.CryptoRejected)return "The receiver could not verify PIN setup. Check the displayed code and try again. Windows audio was not changed.";
        if(progress.Outcome==PairSetupOutcome.TransportFailed)return "Receiver PIN setup lost its connection during verification. Try again. Windows audio was not changed.";
        if(progress.Outcome==PairSetupOutcome.HttpRejected)return "The receiver denied PIN setup during verification. Windows audio was not changed.";
        return "Receiver PIN setup could not complete verification. Windows audio was not changed.";
    }
    private void ReceivePairSetupDiagnostic(byte[] bytes)
    {
        using var document=Parse(bytes,["id","stage","outcome","http_status","tlv_error","transport_issue","pin_requested","http_auth","framing_issue","response_protocol","response_framing","cseq_present"]);var value=document.RootElement;
        Pending pending=Volatile.Read(ref _pending)??throw new InvalidDataException("Unrequested pairing observation.");
        int stage=value.GetProperty("stage").GetInt32(),outcome=value.GetProperty("outcome").GetInt32(),issue=value.GetProperty("transport_issue").GetInt32();
        int? status=value.GetProperty("http_status").ValueKind==JsonValueKind.Null?null:value.GetProperty("http_status").GetInt32();
        int? tlv=value.GetProperty("tlv_error").ValueKind==JsonValueKind.Null?null:value.GetProperty("tlv_error").GetInt32();
        bool pin=value.GetProperty("pin_requested").GetBoolean(),http=value.GetProperty("http_auth").GetBoolean();
        int framingIssue=value.GetProperty("framing_issue").GetInt32(),protocol=value.GetProperty("response_protocol").GetInt32(),framing=value.GetProperty("response_framing").GetInt32();bool cseq=value.GetProperty("cseq_present").GetBoolean();
        if(pending.RequestPin is null||pending.Result.Task.IsCompleted||value.GetProperty("id").GetInt64()!=pending.Id||stage is <1 or >7||outcome is <0 or >7||issue is <0 or >4||status is <100 or >599||tlv is <0 or >255||framingIssue is <0 or >17||protocol is <0 or >3||framing is <0 or >4||!http||pin!=(stage>=4)||outcome==1&&stage!=7)
            throw new InvalidDataException("Invalid pairing observation.");
        lock(_stateGate)
        {
            if(_pairSetup is {} previous && (previous.Outcome!=PairSetupOutcome.InProgress||stage<(int)previous.Stage))throw new InvalidDataException("Stale pairing observation.");
            _pairSetupRequest=pending.Id;
            _pairSetup=new((PairSetupStage)stage,(PairSetupOutcome)outcome,status,tlv,(PairSetupTransportIssue)issue,pin,http,false,(PairSetupFramingIssue)framingIssue,(HttpResponseProtocol)protocol,(HttpResponseFraming)framing,cseq);
        }
    }
    private static PtpPacketTelemetry? ReadPackets(JsonElement member)
    {
        if (!member.TryGetProperty("packets", out var value) || value.ValueKind == JsonValueKind.Null) return null;
        using var doc = Parse(JsonSerializer.SerializeToUtf8Bytes(value), ["tx_cycles","tx_failed_cycles","tx_announces","rx_event","rx_general","rx_envelope_rejected","rx_ignored","probe_requests","probe_rejected","probe_responses"]);
        var p = doc.RootElement;
        var state = new PtpPacketTelemetry(p.GetProperty("tx_cycles").GetUInt32(),p.GetProperty("tx_failed_cycles").GetUInt32(),p.GetProperty("tx_announces").GetUInt32(),p.GetProperty("rx_event").GetUInt32(),p.GetProperty("rx_general").GetUInt32(),p.GetProperty("rx_envelope_rejected").GetUInt32(),p.GetProperty("rx_ignored").GetUInt32(),p.GetProperty("probe_requests").GetUInt32(),p.GetProperty("probe_rejected").GetUInt32(),p.GetProperty("probe_responses").GetUInt32());
        ulong received=(ulong)state.RxEvent+state.RxGeneral;
        if (state.TxFailedCycles>state.TxCycles || state.TxAnnounces>state.TxCycles || state.RxEnvelopeRejected>received || state.RxIgnored>received || state.ProbeRequests>state.RxEvent || state.ProbeRejected>state.ProbeRequests || state.ProbeResponses>state.ProbeRequests)
            throw new InvalidDataException("Invalid PTP packet observation.");
        return state;
    }
    private void ReceiveClock(byte[] bytes)
    {
        using var document = Parse(bytes, ["id", "members"]); var root = document.RootElement;
        Pending pending = Volatile.Read(ref _pending) ?? throw new InvalidDataException("Unrequested preparation clock state.");
        if (!pending.Preparing || pending.Result.Task.IsCompleted || root.GetProperty("id").GetInt64() != pending.Id || root.GetProperty("members").ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Invalid preparation clock request.");
        var members = new Dictionary<(uint,int),MemberClockTelemetry>();
        foreach (var member in root.GetProperty("members").EnumerateArray())
        {
            string[] fields = ["logical","member","observed","samples","fresh_samples","clock_activity_fresh","qualified","tracked_clocks","stage","sync_seen","follow_up_seen","one_step_seen","announce_binding_fresh","timing_role","probe_seen","probe_answered","fresh_probe_samples","probe_settled","sender_clock_advertised"];
            // Archived scalar frames predate packet observations. Missing/null
            // remains unavailable, never a claim of zero traffic.
            if (member.TryGetProperty("packets", out _)) fields = [..fields,"packets"];
            using var item = Parse(JsonSerializer.SerializeToUtf8Bytes(member), fields);
            var value = item.RootElement; uint logical = value.GetProperty("logical").GetUInt32();
            var state = new MemberClockTelemetry(value.GetProperty("member").GetInt32(),value.GetProperty("observed").GetBoolean(),value.GetProperty("samples").GetInt32(),value.GetProperty("fresh_samples").GetInt32(),value.GetProperty("clock_activity_fresh").GetBoolean(),value.GetProperty("qualified").GetBoolean(),value.GetProperty("tracked_clocks").GetInt32(),value.GetProperty("stage").GetInt32(),value.GetProperty("sync_seen").GetInt64(),value.GetProperty("follow_up_seen").GetInt64(),value.GetProperty("one_step_seen").GetInt64(),value.GetProperty("announce_binding_fresh").GetBoolean(),(ReceiverTimingRole)value.GetProperty("timing_role").GetInt32(),value.GetProperty("probe_seen").GetInt64(),value.GetProperty("probe_answered").GetInt64(),value.GetProperty("fresh_probe_samples").GetInt32(),value.GetProperty("probe_settled").GetBoolean(),value.GetProperty("sender_clock_advertised").GetBoolean(),ReadPackets(value));
            bool foreignReady=state.Observed&&state.Samples==3&&state.FreshSamples==3&&state.ClockActivityFresh&&state.AnnounceBindingFresh;
            bool senderReady=state.SenderClockAdvertised&&state.ProbeAnswered>=3&&state.FreshProbeSamples==3&&state.ProbeSettled;
            var expectedRole=foreignReady?senderReady?ReceiverTimingRole.ConflictingEvidence:ReceiverTimingRole.ForeignMaster:senderReady?ReceiverTimingRole.LocalSender:ReceiverTimingRole.Unqualified;
            if (members.Count >=32 || state.Member is <1 or >2 || state.Samples is <0 or >3 || state.FreshSamples is <0 or >3 || state.FreshSamples > state.Samples || state.TrackedClocks is <0 or >255 || state.Stage is <0 or >1 || state.SyncSeen is <0 or >uint.MaxValue || state.FollowUpSeen is <0 or >uint.MaxValue || state.OneStepSeen<0 || state.OneStepSeen>state.SyncSeen ||
                !state.Observed && (state.Samples !=0 || state.FreshSamples !=0 || state.ClockActivityFresh || state.AnnounceBindingFresh ) || state.ProbeSeen is <0 or >uint.MaxValue || state.ProbeAnswered<0 || state.ProbeAnswered>state.ProbeSeen || state.FreshProbeSamples is <0 or >3 || state.FreshProbeSamples>state.ProbeAnswered || state.TimingRole!=expectedRole || state.Qualified!=(expectedRole is ReceiverTimingRole.ForeignMaster or ReceiverTimingRole.LocalSender) || !members.TryAdd((logical,state.Member),state))
                throw new InvalidDataException("Invalid preparation clock scalar.");
        }
        var grouped = members.GroupBy(pair => pair.Key.Item1).ToDictionary(group => group.Key,group => group.Select(pair => pair.Value).OrderBy(state => state.Member).ToImmutableArray());
        lock (_stateGate)
        {
            if (_clockReceived || _expectedLogicalIds is null || !_expectedLogicalIds.SetEquals(grouped.Keys) || grouped.Any(pair => pair.Value[0].Member !=1 || _expectedMemberCounts is not null && pair.Value.Length != _expectedMemberCounts[pair.Key]))
                throw new InvalidDataException("Unrequested preparation clock inventory.");
            _clock=grouped; _clockReceived=true;
        }
    }
    private static HostCleanupState? ReadCleanup(JsonElement item)
    {
        if(!item.TryGetProperty("cleanup",out var value))return null;
        using var doc=Parse(JsonSerializer.SerializeToUtf8Bytes(value),["attempted","acknowledged","control_joined","clock_stopped"]);var p=doc.RootElement;
        int attempted=p.GetProperty("attempted").GetInt32(),acknowledged=p.GetProperty("acknowledged").GetInt32();
        bool control=p.GetProperty("control_joined").GetBoolean(),clock=p.GetProperty("clock_stopped").GetBoolean();
        if(attempted is <0 or >2||acknowledged<0||acknowledged>attempted||item.GetProperty("active").GetBoolean()&&(control||clock))throw new InvalidDataException("Invalid cleanup observations.");
        return new(attempted,acknowledged,control,clock);
    }
    private void ReceiveStates(byte[] bytes)
    {
        using var document = Parse(bytes, ["sequence", "groups"]);
        var root = document.RootElement;
        if (root.GetProperty("sequence").GetInt64() != _stateSequence || root.GetProperty("groups").ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Invalid receiver status sequence.");
        Dictionary<uint, HostLogicalState> states = [];
        foreach (var group in root.GetProperty("groups").EnumerateArray())
        {
            string[] fields=["logical", "active", "volume", "generation", "applied_ms", "settled", "input_frames", "nonzero_samples", "peak", "encoded_units", "sent_units", "sent_bytes", "fault"];
            if(group.TryGetProperty("cleanup",out _))fields=[..fields,"cleanup"];
            using var parsed=Parse(JsonSerializer.SerializeToUtf8Bytes(group),fields);
            var item = parsed.RootElement; uint logical = item.GetProperty("logical").GetUInt32();
            int volume = item.GetProperty("volume").GetInt32(), applied = item.GetProperty("applied_ms").GetInt32();
            long generation = item.GetProperty("generation").GetInt64();
            if (logical == 0 || volume is < 0 or > 100 || applied is < 0 or > 1000 || applied % 5 != 0 || generation < 0 ||
                !states.TryAdd(logical, new(logical, item.GetProperty("active").GetBoolean(), volume, generation, applied, item.GetProperty("settled").GetBoolean(),
                    item.GetProperty("input_frames").GetInt64(), item.GetProperty("nonzero_samples").GetInt64(), item.GetProperty("peak").GetInt32(), item.GetProperty("encoded_units").GetInt64(), item.GetProperty("sent_units").GetInt64(), item.GetProperty("sent_bytes").GetInt64(), item.GetProperty("fault").GetInt32(),ReadCleanup(item))))
                throw new InvalidDataException("Invalid receiver status.");
        }
        if (states.Values.Any(state => state.InputFrames < 0 || state.NonzeroSamples < 0 || (ulong)state.NonzeroSamples > (ulong)state.InputFrames * 2 || state.Peak is < 0 or > 32768 || state.EncodedUnits < 0 || state.SentUnits < 0 || state.SentUnits > state.EncodedUnits || state.SentBytes < 0 || state.Fault is < 0 or > 4))
            throw new InvalidDataException("Invalid signal counters.");
        if (states.Count is < 1 or > 16) throw new InvalidDataException("Invalid receiver inventory.");
        lock (_stateGate)
        {
            if (_expectedLogicalIds is null || !_expectedLogicalIds.SetEquals(states.Keys) || _expectedMemberCounts is not null && states.Any(pair=>pair.Value.Cleanup is {} cleanup&&cleanup.Attempted>_expectedMemberCounts[pair.Key])) throw new InvalidDataException("Unrequested receiver inventory.");
            if (_stateSequence != 0 && (!_logicalStates.Keys.ToHashSet().SetEquals(states.Keys) ||
                states.Any(pair => !_logicalStates[pair.Key].Active && pair.Value.Active || pair.Value.Generation < _logicalStates[pair.Key].Generation || pair.Value.InputFrames < _logicalStates[pair.Key].InputFrames ||
                    pair.Value.NonzeroSamples < _logicalStates[pair.Key].NonzeroSamples || pair.Value.Peak < _logicalStates[pair.Key].Peak || pair.Value.EncodedUnits < _logicalStates[pair.Key].EncodedUnits || pair.Value.SentUnits < _logicalStates[pair.Key].SentUnits || pair.Value.SentBytes < _logicalStates[pair.Key].SentBytes)))
                throw new InvalidDataException("Receiver status cannot replace or reconnect a room.");
            _logicalStates = states; _stateSequence = checked(_stateSequence + 1);
        }
    }
    private void ReceiveCapture(byte[] bytes)
    {
        if (Volatile.Read(ref _captureEverEnabled) == 0) throw new InvalidDataException("Unrequested audio capture.");
        if (bytes.Length <= 32 || (bytes.Length - 32) % 4 != 0) throw new InvalidDataException("Invalid captured PCM frame.");
        long sequence = BinaryPrimitives.ReadInt64LittleEndian(bytes), position = BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(8));
        if (sequence != _captureSequence || position != _capturePosition) throw new InvalidDataException("Capture lost its continuous stereo timeline.");
        _captureSequence = checked(_captureSequence + 1); _capturePosition = checked(_capturePosition + (bytes.Length - 32) / 4);
        if (Volatile.Read(ref _captureActive) == 0) return; // Explicit stopping only.
        if (!_capture.Writer.TryWrite(new(sequence, position, Format, bytes.AsSpan(32))))
            throw new RoomFlowException(ErrorCode.CaptureFailed, "Audio processing fell behind. Playback stopped without dropping captured sound.");
    }
    private static ErrorCode? ErrorCodeFor(string? error) => error switch
    {
        "receiver-audio-unsupported" => ErrorCode.UnsupportedReceiver,
        "receiver-access-denied" => ErrorCode.PairingRejected,
        "receiver-clock-unqualified" or "encoder-prepare-failed" => ErrorCode.SessionFailed,
        "engine-prepare-failed" => ErrorCode.PairingRejected,
        "pairing-failed" or "pairing-needs-idle-host" => ErrorCode.PairingRejected,
        "delay-failed" or "engine-already-prepared" or "engine-send-failed" or "volume-failed" or "engine-stop-failed" or "engine-not-prepared" => ErrorCode.SessionFailed,
        "capture-single-use" or "capture-start-failed" => ErrorCode.CaptureFailed,
        _ => null
    };
    private void Fail(Exception error)
    {
        var current=Volatile.Read(ref _pending);
        var failure = current is {Preparing:true}?PreparationFailureFor(error,current):error as RoomFlowException ?? new RoomFlowException(ErrorCode.EngineExited, "The audio host connection failed. Playback stopped.",error);
        if (Interlocked.CompareExchange(ref _terminalFailure, failure, null) is not null) return;
        _hello.TrySetException(failure); _completion.TrySetException(failure);
        Volatile.Read(ref _pending)?.Result.TrySetException(failure);
        Volatile.Read(ref _pending)?.Written.TrySetException(failure);
        _capture.Writer.TryComplete(failure);
    }
    private static JsonDocument Parse(byte[] bytes, string[] fields)
    {
        var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16 });
        try
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Invalid host message.");
            HashSet<string> names = new(StringComparer.Ordinal);
            foreach (var field in document.RootElement.EnumerateObject()) if (!names.Add(field.Name)) throw new InvalidDataException("Duplicate host field.");
            if (!names.SetEquals(fields)) throw new InvalidDataException("Unexpected or missing host field.");
            return document;
        }
        catch { document.Dispose(); throw; }
    }
    private sealed record Pending(long Id, Func<CancellationToken, Task<string?>>? RequestPin, CancellationToken Cancellation)
    {
        public TaskCompletionSource Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Written { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Preparing;
        public int PreparationSequence;
        public volatile PreparationFailureDetails? NativePreparation;
        public bool PinRequested;
        public HostPeerAuthorization? Peer;
    }
    private sealed record PcmSubmission(long Position, ReadOnlyMemory<byte> Bytes);
}

public sealed record HostPeerAuthorization(string PeerId, byte[] Ltpk);

public static class HostFrame
{
    public static async Task WriteAsync(Stream stream, byte kind, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
    {
        if (bytes.Length is <= 0 or > 65536) throw new InvalidDataException("Invalid audio host frame size.");
        byte[] header = new byte[5]; header[0] = kind;
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(1), bytes.Length);
        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }
    public static async Task<(byte Kind, byte[] Bytes)> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        byte[] header = new byte[5]; await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        int length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(1));
        if (length is <= 0 or > 65536) throw new InvalidDataException("Invalid audio host frame size.");
        byte[] bytes = new byte[length]; await stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
        return (header[0], bytes);
    }
}

public sealed record HostLogicalState(uint Logical, bool Active, int Volume, long Generation, int AppliedMilliseconds, bool Settled, long InputFrames = 0, long NonzeroSamples = 0, int Peak = 0, long EncodedUnits = 0, long SentUnits = 0, long SentBytes = 0, int Fault = 0,HostCleanupState? Cleanup=null);
public sealed record HostCleanupState(int Attempted,int Acknowledged,bool ControlJoined,bool ClockStopped);
