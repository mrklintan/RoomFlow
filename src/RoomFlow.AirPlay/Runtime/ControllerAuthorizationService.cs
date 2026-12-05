using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using RoomFlow.Core;

namespace RoomFlow.AirPlay.Runtime;

// Invoked only by explicit Start or optional Authorize actions. It adds this controller's normal
// sender authorization; it never unpairs or edits the receiver's stereo group.
[SupportedOSPlatform("windows")]
public sealed class ControllerAuthorizationService(IReceiverCatalog catalog, IAtomicCredentialStore credentials,
    IReceiverPinPrompt prompt, string applicationDirectory, string authorizationDirectory) : IReceiverAuthorization, IAsyncDisposable
{
    private readonly SemaphoreSlim _serial = new(1);
    private readonly object _state = new();
    private CancellationTokenSource? _active;
    private NativeAudioHost? _pendingHost;
    private PairSetupAttempt? _lastAttempt;
    private long _attemptNumber;
    private long? _issuedPairRequest;
    public PairSetupAttempt? LastAttempt => Volatile.Read(ref _lastAttempt);
    private void BeginAttempt(ReceiverDescriptor member,int ordinal)
    {
        _issuedPairRequest=null;
        var decision=ReceiverAuthenticationPolicy.Select(member);
        Volatile.Write(ref _lastAttempt,new(Interlocked.Increment(ref _attemptNumber),ordinal,(decision.Features&((1UL<<43)|(1UL<<46)|(1UL<<48)|(1UL<<51)))!=0,(decision.Features&(1UL<<27))!=0,new(PairSetupStage.Unknown,PairSetupOutcome.InProgress,null,null,PairSetupTransportIssue.None,false,true)));
    }
    private void CaptureAttempt()
    {
        if(_issuedPairRequest is {} request&&LastAttempt is {} attempt&&_pendingHost?.PairSetupDiagnosticFor(request) is {} progress&&(attempt.Progress.Outcome==PairSetupOutcome.InProgress||progress.Outcome!=PairSetupOutcome.InProgress))Volatile.Write(ref _lastAttempt,attempt with{Progress=progress});
    }
    private void FailAttempt(PairSetupOutcome outcome,PairSetupTransportIssue issue=PairSetupTransportIssue.None)
    {
        CaptureAttempt();if(LastAttempt is {} attempt&&attempt.Progress.Outcome==PairSetupOutcome.InProgress)Volatile.Write(ref _lastAttempt,attempt with{Progress=attempt.Progress with{Outcome=outcome,TransportIssue=issue}});
    }
    private FileStream? _pendingOwner;
    private readonly Func<NativeAudioHost>? _testHostFactory;
    public ReceiverAuthorizationInfo GetInfo(ReceiverId receiver) => ReceiverAuthenticationPolicy.Describe(catalog.Resolve(receiver).Members);
    public bool CleanupPending => _pendingHost is not null || _pendingOwner is not null;
    private static readonly JsonSerializerOptions Json = new()
    { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, RespectRequiredConstructorParameters = true };

    internal ControllerAuthorizationService(IReceiverCatalog catalog, IAtomicCredentialStore credentials, IReceiverPinPrompt prompt,
        string applicationDirectory, string authorizationDirectory, Func<NativeAudioHost> testHostFactory)
        : this(catalog, credentials, prompt, applicationDirectory, authorizationDirectory) => _testHostFactory = testHostFactory;

    public Task EnsureForStartAsync(SessionRequest request, CancellationToken token) =>
        EnsureForStartAsync(request.Targets ?? catalog, request.Receivers.Select(room => room.Id), token);
    public Task EnsureForStartAsync(IEnumerable<ReceiverId> logicalReceivers, CancellationToken token) =>
        EnsureForStartAsync(catalog, logicalReceivers, token);
    private async Task EnsureForStartAsync(IReceiverCatalog targets, IEnumerable<ReceiverId> logicalReceivers, CancellationToken cancellationToken)
    {
        var selected = targets.ResolveSelection(logicalReceivers);
        foreach (var receiver in selected)
        {
            cancellationToken.ThrowIfCancellationRequested(); targets.EnsureCurrentSelection(selected);
            await AuthorizeCoreAsync(targets, receiver.Logical.Id, true, selected, cancellationToken).ConfigureAwait(false);
        }
        cancellationToken.ThrowIfCancellationRequested(); targets.EnsureCurrentSelection(selected);
    }
    public Task AuthorizeAsync(ReceiverId logicalReceiver, CancellationToken cancellationToken) => AuthorizeCoreAsync(catalog, logicalReceiver, false, default, cancellationToken);
    private async Task AuthorizeCoreAsync(IReceiverCatalog targets, ReceiverId logicalReceiver, bool missingOnly, System.Collections.Immutable.ImmutableArray<ResolvedReceiver> selection, CancellationToken cancellationToken)
    {
        await _serial.WaitAsync(cancellationToken).ConfigureAwait(false);
        NativeAudioHost.StoredController? identity = null;
        CancellationTokenSource? active = null;
        bool pinCancelled = false;
        try
        {
            await CleanupAsync().ConfigureAwait(false);
            // Keep the last actual setup across a later Start that only reuses credentials.
            // BeginAttempt replaces it only when another pair exchange is really planned.
            active = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            lock (_state) _active = active;
            cancellationToken = active.Token;
            if (missingOnly) targets.EnsureCurrentSelection(selection);
            var resolved = targets.Resolve(logicalReceiver);
            var info = ReceiverAuthenticationPolicy.Describe(resolved.Members);
            if (info.Mode == ReceiverAuthorizationMode.Blocked) throw new RoomFlowException(ErrorCode.PairingRequired, info.Message);
            if (info.Mode == ReceiverAuthorizationMode.EncryptedSession) return; // No PIN, credential write or network side effect.
            var pairingMembers = new List<ReceiverDescriptor>();
            foreach (var member in resolved.Members)
            {
                if (ReceiverAuthenticationPolicy.Select(member).Mode != ReceiverAuthorizationMode.PinSetup) continue;
                if (missingOnly)
                {
                    byte[]? existing = await credentials.LoadAsync(member.Id, cancellationToken).ConfigureAwait(false);
                    if (existing is not null) { CryptographicOperations.ZeroMemory(existing); continue; }
                }
                pairingMembers.Add(member);
            }
            if (pairingMembers.Count == 0) return; // Existing credentials are validated by normal encrypted Prepare; never repaired or replaced here.
            BeginAttempt(pairingMembers[0],1);
            _pendingOwner = await Task.Run(AcquireOwner, cancellationToken).ConfigureAwait(false);
            identity = await IdentityAsync(cancellationToken).ConfigureAwait(false);
            if (missingOnly) catalog.EnsureCurrentSelection(selection);
            _pendingHost = _testHostFactory?.Invoke() ?? new NativeAudioHost(targets, credentials, applicationDirectory);
            NativeHostConnection connection = await _pendingHost.AuthorizationConnectionAsync(cancellationToken).ConfigureAwait(false);
            for(int memberIndex=0;memberIndex<pairingMembers.Count;memberIndex++)
            {
                var member=pairingMembers[memberIndex];if(memberIndex!=0)BeginAttempt(member,memberIndex+1);
                cancellationToken.ThrowIfCancellationRequested();
                if (missingOnly) catalog.EnsureCurrentSelection(selection);
                int[] seed = identity.SigningSeed.Select(b => (int)b).ToArray();
                HostPeerAuthorization peer;
                try
                {
                    peer = await connection.PairAsync(new { op = "pair", controller = identity.ControllerId,
                        pairing_id = identity.PairingId, signing_seed = seed, address = NativeAudioHost.Address(member) },
                        async token =>
                        {
                            if (missingOnly) catalog.EnsureCurrentSelection(selection);
                            string? pin = await prompt.RequestAsync(member.DisplayName, token).ConfigureAwait(false);
                            if(pin is null&&!token.IsCancellationRequested)pinCancelled=true;
                            token.ThrowIfCancellationRequested();
                            if (missingOnly) catalog.EnsureCurrentSelection(selection);
                            return pin;
                        }, cancellationToken, request=>_issuedPairRequest=request).ConfigureAwait(false);
                }
                finally { Array.Clear(seed); CaptureAttempt(); }
                byte[] secret = JsonSerializer.SerializeToUtf8Bytes(new NativeAudioHost.StoredPeer(peer.PeerId, peer.Ltpk), Json);
                // Once M6 is verified, retain its public credential even if the UI
                // cancellation races this durable save. Never strand a completed
                // receiver authorization by discarding the verified response.
                try
                {
                    if (missingOnly)
                    {
                        if (!await credentials.SaveIfMissingAsync(member.Id, secret, CancellationToken.None).ConfigureAwait(false))
                            throw new RoomFlowException(ErrorCode.PairingRequired, "Receiver authorization changed during setup. The existing credential was preserved; Start was cancelled.");
                    }
                    else await credentials.SaveAsync(member.Id, secret, CancellationToken.None).ConfigureAwait(false);
                }
                finally { CryptographicOperations.ZeroMemory(secret); }
            }
        }
        catch(OperationCanceledException){FailAttempt(cancellationToken.IsCancellationRequested||pinCancelled?PairSetupOutcome.Cancelled:PairSetupOutcome.TransportFailed,cancellationToken.IsCancellationRequested||pinCancelled?PairSetupTransportIssue.None:PairSetupTransportIssue.Timeout);throw;}
        catch (CryptographicException error) { FailAttempt(PairSetupOutcome.CryptoRejected); throw new RoomFlowException(ErrorCode.PairingRequired, "Saved controller authorization could not be read safely. No new controller identity replaced it.",error); }
        catch(Exception error){FailAttempt(error is IOException?PairSetupOutcome.TransportFailed:PairSetupOutcome.ProtocolInvalid,error is IOException?PairSetupTransportIssue.Other:PairSetupTransportIssue.None);throw;}
        finally
        {
            CaptureAttempt();
            if (identity is not null) CryptographicOperations.ZeroMemory(identity.SigningSeed);
            try { await CleanupAsync().ConfigureAwait(false); }
            finally
            {
                lock (_state) _active = null;
                active?.Dispose(); _serial.Release();
            }
        }
    }
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        Task cancelled;
        lock (_state) cancelled = _active?.CancelAsync() ?? Task.CompletedTask;
        await cancelled.ConfigureAwait(false);
        await _serial.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { await CleanupAsync().ConfigureAwait(false); }
        finally { _serial.Release(); }
    }
    private async Task CleanupAsync()
    {
        if (_pendingHost is not null) { await _pendingHost.DisposeAsync().ConfigureAwait(false); _pendingHost = null; }
        _pendingOwner?.Dispose(); _pendingOwner = null;
    }
    public async ValueTask DisposeAsync() => await StopAsync(CancellationToken.None).ConfigureAwait(false);

    private async Task<NativeAudioHost.StoredController> IdentityAsync(CancellationToken cancellationToken)
    {
        byte[]? saved = await credentials.LoadAsync(NativeAudioHost.ControllerCredentialId, cancellationToken).ConfigureAwait(false);
        if (saved is null)
        {
            // A lost controller key must never silently strand existing receiver
            // authorizations by generating another identity over their records.
            if (!await credentials.IsEmptyAsync(cancellationToken).ConfigureAwait(false))
                throw new RoomFlowException(ErrorCode.PairingRequired, "The saved controller identity is missing. Restore it before authorizing another receiver.");
            byte[] mac = RandomNumberGenerator.GetBytes(6); mac[0] = (byte)((mac[0] & 0xFC) | 0x02);
            var created = new NativeAudioHost.StoredController(string.Join(':', mac.Select(b => b.ToString("X2", System.Globalization.CultureInfo.InvariantCulture))),
                Guid.NewGuid().ToString("D"), RandomNumberGenerator.GetBytes(32));
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(created, Json);
            try
            {
                // Persist BEFORE the receiver can accept M5. A cancelled first
                // attempt retains the same protected identity for a later action.
                _ = await credentials.SaveIfMissingAsync(NativeAudioHost.ControllerCredentialId, bytes, cancellationToken).ConfigureAwait(false);
            }
            finally { CryptographicOperations.ZeroMemory(bytes); CryptographicOperations.ZeroMemory(created.SigningSeed); }
            saved = await credentials.LoadAsync(NativeAudioHost.ControllerCredentialId, cancellationToken).ConfigureAwait(false)
                ?? throw new CryptographicException("Controller identity was not retained.");
        }
        NativeAudioHost.StoredController? parsedIdentity = null;
        try
        {
            var identity = parsedIdentity = JsonSerializer.Deserialize<NativeAudioHost.StoredController>(saved, Json) ?? throw new JsonException();
            if (identity.SigningSeed is not { Length: 32 } || identity.SigningSeed.All(value => value == 0) || !Guid.TryParseExact(identity.PairingId, "D", out _) ||
                identity.ControllerId is not { Length: 17 } || identity.ControllerId.Where((_, i) => i % 3 == 2).Any(c => c != ':') ||
                identity.ControllerId.Where((_, i) => i % 3 != 2).Any(c => !Uri.IsHexDigit(c)))
                throw new JsonException();
            return identity;
        }
        catch (JsonException error)
        {
            if (parsedIdentity?.SigningSeed is not null) CryptographicOperations.ZeroMemory(parsedIdentity.SigningSeed);
            throw new RoomFlowException(ErrorCode.PairingRequired, "The saved controller identity is invalid. It was not replaced.",error);
        }
        finally { CryptographicOperations.ZeroMemory(saved); }
    }

    private FileStream AcquireOwner()
    {
        if (!Path.IsPathFullyQualified(authorizationDirectory) || authorizationDirectory.StartsWith(@"\\", StringComparison.Ordinal))
            throw new InvalidDataException("Authorization requires a local state directory.");
        for (string? part = authorizationDirectory; part is not null; part = Path.GetDirectoryName(part))
            if (Directory.Exists(part) && (File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Authorization state cannot use a reparse point.");
        Directory.CreateDirectory(authorizationDirectory);
        string path = Path.Combine(authorizationDirectory, "authorization-v1.owner");
        if (File.Exists(path) && (File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new InvalidDataException("Authorization ownership requires an ordinary local file.");
        try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new RoomFlowException(ErrorCode.PairingRequired, "Another RoomFlow authorization is active. Finish or cancel it before continuing."); }
    }
}
