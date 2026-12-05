using System.Collections.Immutable;
using System.Text.Json;
using RoomFlow.AirPlay.Runtime;
using RoomFlow.Application;
using RoomFlow.Core;

namespace RoomFlow.Tests;

public sealed class ControllerAuthorizationServiceTests
{
    private static readonly ReceiverId Receiver = new("device:AABBCCDDEEFF");

    [Fact]
    public async Task ControllerIdentityIsDurableBeforePairingAndOnlyVerifiedPeerIsSavedWithoutPin()
    {
        using var state = new State(); var store = new Store(); var catalog = new Catalog();
        var (app, native) = GuardianControlTests.MemoryPipe.Pair(); var connection = new NativeHostConnection(app, app);
        var host = new NativeAudioHost(catalog, store, connection, () => { native.Dispose(); return Task.CompletedTask; });
        await using var service = new ControllerAuthorizationService(catalog, store, new Prompt("1234"), state.Path, state.Path, () => host);
        var pipeline = new TestSessionPipeline(); var coordinator = new SessionCoordinator(pipeline);
        Task server = AuthorizeServer(native, () =>
        {
            Assert.Empty(pipeline.Calls);
            Assert.True(store.Data.ContainsKey(NativeAudioHost.ControllerCredentialId));
            using var identity = JsonDocument.Parse(store.Data[NativeAudioHost.ControllerCredentialId]);
            Assert.True(Guid.TryParseExact(identity.RootElement.GetProperty("pairingId").GetString(), "D", out _));
            Assert.Equal(32, identity.RootElement.GetProperty("signingSeed").GetBytesFromBase64().Length);
        }, false);
        var start = new ExplicitSessionStart(catalog, service, coordinator);
        Assert.Equal(SessionStartResult.Started,await start.RunAsync(new([new(Receiver,new(100,25))]),()=>true,()=>Task.CompletedTask,default));
        await server.WaitAsync(TimeSpan.FromSeconds(3)); await coordinator.CloseAsync();
        Assert.False(service.CleanupPending); Assert.Equal(2, store.Data.Count);
        using var peer = JsonDocument.Parse(store.Data[Receiver]);
        Assert.Equal("synthetic-peer", peer.RootElement.GetProperty("peerId").GetString());
        Assert.False(peer.RootElement.TryGetProperty("pin", out _));
        var previousSetup=service.LastAttempt;Assert.Equal(PairSetupOutcome.Succeeded,previousSetup?.Progress.Outcome);
        byte[] beforePeer=store.Data[Receiver].ToArray();await service.EnsureForStartAsync([Receiver],default);
        Assert.Same(previousSetup,service.LastAttempt);Assert.Equal(beforePeer,store.Data[Receiver]);Assert.Equal(2,store.Data.Count);
    }

    [Fact]
    public async Task CancelledPinKeepsControllerIdentityButDoesNotSaveUnverifiedPeer()
    {
        using var state = new State(); var store = new Store(); var catalog = new Catalog();
        var (app, native) = GuardianControlTests.MemoryPipe.Pair(); var connection = new NativeHostConnection(app, app);
        var host = new NativeAudioHost(catalog, store, connection, () => { native.Dispose(); return Task.CompletedTask; });
        await using var service = new ControllerAuthorizationService(catalog, store, new Prompt(null), state.Path, state.Path, () => host);
        Task server = AuthorizeServer(native, () => { }, true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.EnsureForStartAsync([Receiver], default));
        await server.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(store.Data.ContainsKey(NativeAudioHost.ControllerCredentialId)); Assert.False(store.Data.ContainsKey(Receiver)); Assert.False(service.CleanupPending);
        Assert.Equal(PairSetupOutcome.Cancelled,service.LastAttempt?.Progress.Outcome);Assert.Equal(PairSetupTransportIssue.None,service.LastAttempt?.Progress.TransportIssue);
    }

    [Fact]
    public async Task MissingControllerWithExistingPeerNeverCreatesAnotherIdentityOrStartsAHost()
    {
        using var state = new State(); var store = new Store(); store.Data.Add(Receiver, new byte[] { 1 });
        bool started = false;
        await using var service = new ControllerAuthorizationService(new Catalog(), store, new Prompt("1234"), state.Path, state.Path,
            () => { started = true; throw new InvalidOperationException("A host must not start."); });
        var error = await Assert.ThrowsAsync<RoomFlowException>(() => service.AuthorizeAsync(Receiver, default));
        Assert.Equal(ErrorCode.PairingRequired, error.Code); Assert.False(started); Assert.False(store.Data.ContainsKey(NativeAudioHost.ControllerCredentialId));
    }

    [Fact]
    public async Task UnknownCleanupRetainsAuthorizationOwnerUntilSameHostReapSucceeds()
    {
        using var state = new State(); var store = new Store(); var catalog = new Catalog(); int reaps = 0;
        var (app, native) = GuardianControlTests.MemoryPipe.Pair(); var connection = new NativeHostConnection(app, app);
        var host = new NativeAudioHost(catalog, store, connection, () => ++reaps == 1 ? Task.FromException(new IOException("Synthetic cleanup still pending.")) : Task.CompletedTask);
        await using var service = new ControllerAuthorizationService(catalog, store, new Prompt("1234"), state.Path, state.Path, () => host);
        Task server = AuthorizeServer(native, () => { }, false);
        await Assert.ThrowsAsync<IOException>(() => service.AuthorizeAsync(Receiver, default));
        Assert.True(service.CleanupPending);
        Assert.Throws<IOException>(() => new FileStream(System.IO.Path.Combine(state.Path, "authorization-v1.owner"), FileMode.Open, FileAccess.ReadWrite, FileShare.None));
        await service.StopAsync(default); await server.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.False(service.CleanupPending); Assert.Equal(2, reaps);
    }

    [Fact]public async Task SavedAuthorizationIsNotPromptedRepairedOrReplacedOnNormalStart()
    {
        using var state=new State();var store=new Store();byte[] original=[1,2,3];store.Data[Receiver]=original.ToArray();int starts=0;
        await using var service=new ControllerAuthorizationService(new Catalog{UnknownKind=true},store,new Prompt("1234"),state.Path,state.Path,()=>{starts++;throw new InvalidOperationException();});
        await service.EnsureForStartAsync([Receiver],default);Assert.Equal(0,starts);Assert.Equal(original,store.Data[Receiver]);Assert.Single(store.Data);
    }
    [Fact]public async Task SonyLikeUnknownKindUsesAdvertisedPinAndWrongPinCannotStartAudioOrSavePeer()
    {
        using var state=new State();var store=new Store();var catalog=new Catalog{UnknownKind=true};var(app,native)=GuardianControlTests.MemoryPipe.Pair();var connection=new NativeHostConnection(app,app);var host=new NativeAudioHost(catalog,store,connection,()=>{native.Dispose();return Task.CompletedTask;});
        await using var service=new ControllerAuthorizationService(catalog,store,new Prompt("0000"),state.Path,state.Path,()=>host);
        Assert.Equal(ReceiverAuthorizationMode.PinSetup,service.GetInfo(Receiver).Mode);var pipeline=new TestSessionPipeline();var coordinator=new SessionCoordinator(pipeline);
        Task server=AuthorizeServer(native,()=>{},false,true);
        var rejection=await Assert.ThrowsAsync<RoomFlowException>(()=>new ExplicitSessionStart(catalog,service,coordinator).RunAsync(new([new(Receiver,new(100,25))]),()=>true,()=>Task.CompletedTask,default));
        await server.WaitAsync(TimeSpan.FromSeconds(3));Assert.Empty(pipeline.Calls);Assert.False(store.Data.ContainsKey(Receiver));Assert.False(service.CleanupPending);
        Assert.Contains("could not verify PIN setup",rejection.Message);Assert.DoesNotContain("HTTP",rejection.Message);Assert.DoesNotContain("diagnostic",rejection.Message);
        Assert.Equal(PairSetupOutcome.TlvRejected,service.LastAttempt?.Progress.Outcome);Assert.Equal(2,service.LastAttempt?.Progress.TlvError);
    }
    [Fact]public async Task ChangedEndpointWhilePinIsOpenCannotSendPinOrContinueAudio()
    {
        using var state=new State();var store=new Store();var catalog=new Catalog{UnknownKind=true};var(app,native)=GuardianControlTests.MemoryPipe.Pair();var connection=new NativeHostConnection(app,app);var host=new NativeAudioHost(catalog,store,connection,()=>{native.Dispose();return Task.CompletedTask;});
        await using var service=new ControllerAuthorizationService(catalog,store,new CallbackPrompt(()=>catalog.Changed=true),state.Path,state.Path,()=>host);
        Task server=Task.Run(async()=>{await Write(native,3,new{protocol=1,pcmRate=44100,channels=2,bits=16,codec="mf-aac",runtimeQualified=false});_=await HostFrame.ReadAsync(native,default);await Write(native,4,new{id=1,state="pin-required"});});
        await Assert.ThrowsAsync<RoomFlowException>(()=>service.EnsureForStartAsync([Receiver],default));await server;Assert.False(store.Data.ContainsKey(Receiver));Assert.False(service.CleanupPending);
    }
    private sealed class CallbackPrompt(Action action):IReceiverPinPrompt{public Task<string?> RequestAsync(string name,CancellationToken token){action();return Task.FromResult<string?>("1234");}}

    [Theory][InlineData(false)][InlineData(true)]public async Task ActualNativePrePinDiagnosticSurvivesAuthorizationCleanupAndExportsWithoutRoomsOrPrivateData(bool framingFailure)
    {
        using var state=new State();var store=new Store();var catalog=new Catalog{UnknownKind=true};var(app,native)=GuardianControlTests.MemoryPipe.Pair();var connection=new NativeHostConnection(app,app);var host=new NativeAudioHost(catalog,store,connection,()=>{native.Dispose();return Task.CompletedTask;});var prompt=new CountingPrompt();
        await using var service=new ControllerAuthorizationService(catalog,store,prompt,state.Path,state.Path,()=>host);
        Task server=Task.Run(async()=>{await Write(native,3,new{protocol=1,pcmRate=44100,channels=2,bits=16,codec="mf-aac",runtimeQualified=false});_=await HostFrame.ReadAsync(native,default);byte[] frame=Convert.FromHexString(File.ReadAllText(System.IO.Path.Combine(AppContext.BaseDirectory,"fixtures",framingFailure?"native-http-framing-25.hex":"native-pair-25.hex")));await native.WriteAsync(frame);await Write(native,0,new{id=1,ok=false,error="pairing-failed"});});
        var failure=await Assert.ThrowsAsync<RoomFlowException>(()=>service.EnsureForStartAsync([Receiver],default));await server;Assert.Contains("before PIN entry",failure.Message);Assert.Equal(0,prompt.Calls);Assert.False(service.CleanupPending);Assert.False(store.Data.ContainsKey(Receiver));
        var attempt=service.LastAttempt!;Assert.Equal(framingFailure?PairSetupStage.PinStart:PairSetupStage.InitialChallenge,attempt.Progress.Stage);Assert.Equal(framingFailure?PairSetupOutcome.TransportFailed:PairSetupOutcome.HttpRejected,attempt.Progress.Outcome);Assert.Equal(framingFailure?200:403,attempt.Progress.HttpStatus);if(framingFailure){Assert.Equal(PairSetupFramingIssue.AmbiguousLength,attempt.Progress.FramingIssue);Assert.Equal(HttpResponseProtocol.Http11,attempt.Progress.ResponseProtocol);Assert.Equal(PairSetupTransportIssue.InvalidFraming,attempt.Progress.TransportIssue);}Assert.False(attempt.Progress.PinRequestReachedApp);
        var diagnostics=new SanitizedDiagnostics();diagnostics.Update(SessionSnapshot.Initial,[],pairing:attempt);using var output=new MemoryStream();await diagnostics.ExportSanitizedAsync(output,default);string json=System.Text.Encoding.UTF8.GetString(output.ToArray());Assert.DoesNotContain("AABB",json);Assert.DoesNotContain("192.0.2.1",json);Assert.DoesNotContain("1234",json);using var doc=JsonDocument.Parse(json);Assert.Equal(0,doc.RootElement.GetProperty("rooms").GetArrayLength());Assert.Equal(framingFailure?200:403,doc.RootElement.GetProperty("pairingAttempt").GetProperty("httpStatus").GetInt32());if(framingFailure)Assert.Equal("AmbiguousLength",doc.RootElement.GetProperty("pairingAttempt").GetProperty("framingIssue").GetString());
    }
    private sealed class CountingPrompt:IReceiverPinPrompt{public int Calls;public Task<string?> RequestAsync(string name,CancellationToken token){Calls++;return Task.FromResult<string?>("1234");}}

    [Theory][InlineData(false)][InlineData(true)]
    public async Task CompletedFirstMemberCannotBecomeSuccessForUnissuedSecondAttempt(bool stale)
    {
        using var state=new State();using var stop=new CancellationTokenSource();var store=new Store();var catalog=new TwoMemberCatalog();var(app,native)=GuardianControlTests.MemoryPipe.Pair();var connection=new NativeHostConnection(app,app);var host=new NativeAudioHost(catalog,store,connection,()=>{native.Dispose();return Task.CompletedTask;});
        store.AfterSaveMissing=id=>{if(id==Receiver){if(stale)catalog.Changed=true;else stop.Cancel();}};
        await using var service=new ControllerAuthorizationService(catalog,store,new Prompt("1234"),state.Path,state.Path,()=>host);var pipeline=new TestSessionPipeline();
        Task server=Task.Run(async()=>{
            await Write(native,3,new{protocol=1,pcmRate=44100,channels=2,bits=16,codec="mf-aac",runtimeQualified=false});
            using(var pair=JsonDocument.Parse((await HostFrame.ReadAsync(native,default)).Bytes))Assert.Equal("pair",pair.RootElement.GetProperty("command").GetProperty("op").GetString());
            await Write(native,4,new{id=1,state="pin-required"});_=await HostFrame.ReadAsync(native,default);
            await Write(native,9,new{id=1,stage=7,outcome=1,http_status=200,tlv_error=(int?)null,transport_issue=0,pin_requested=true,http_auth=true,framing_issue=0,response_protocol=2,response_framing=1,cseq_present=false});
            await Write(native,5,new{id=1,peer_id="synthetic-peer",ltpk=Enumerable.Range(1,32).ToArray()});await Write(native,0,new{id=1,ok=true,error=(string?)null});
            using(var next=JsonDocument.Parse((await HostFrame.ReadAsync(native,default)).Bytes)){Assert.Equal(2,next.RootElement.GetProperty("id").GetInt32());Assert.Equal("stop",next.RootElement.GetProperty("command").GetProperty("op").GetString());}
            await Write(native,0,new{id=2,ok=true,error=(string?)null});native.Dispose();
        });
        Task<SessionStartResult> start=new ExplicitSessionStart(catalog,service,new SessionCoordinator(pipeline)).RunAsync(new([new(TwoMemberCatalog.PairId,new(100,25))]),()=>true,()=>Task.CompletedTask,stop.Token);
        if(stale)await Assert.ThrowsAsync<RoomFlowException>(async()=>await start.WaitAsync(TimeSpan.FromSeconds(3)));else await Assert.ThrowsAnyAsync<OperationCanceledException>(async()=>await start.WaitAsync(TimeSpan.FromSeconds(3)));
        await server.WaitAsync(TimeSpan.FromSeconds(3));Assert.Empty(pipeline.Calls);Assert.True(store.Data.ContainsKey(Receiver));Assert.False(store.Data.ContainsKey(TwoMemberCatalog.Second));Assert.False(service.CleanupPending);
        var attempt=service.LastAttempt!;Assert.Equal(2,attempt.MemberOrdinal);Assert.Equal(PairSetupStage.Unknown,attempt.Progress.Stage);Assert.Equal(stale?PairSetupOutcome.ProtocolInvalid:PairSetupOutcome.Cancelled,attempt.Progress.Outcome);Assert.Null(attempt.Progress.HttpStatus);Assert.False(attempt.Progress.HostRequestedPin);Assert.False(attempt.Progress.PinRequestReachedApp);
        var diagnostics=new SanitizedDiagnostics();diagnostics.Update(SessionSnapshot.Initial,[],pairing:attempt);using var output=new MemoryStream();await diagnostics.ExportSanitizedAsync(output,default);using var exported=JsonDocument.Parse(output.ToArray());Assert.Equal(2,exported.RootElement.GetProperty("pairingAttempt").GetProperty("memberOrdinal").GetInt32());Assert.NotEqual("Succeeded",exported.RootElement.GetProperty("pairingAttempt").GetProperty("outcome").GetString());
    }
    private sealed class TwoMemberCatalog:IReceiverCatalog
    {
        public static ReceiverId PairId{get;}=new("synthetic-two-member-pair");public static ReceiverId Second{get;}=new("device:AABBCCDDEE00");public bool Changed;
        public ResolvedReceiver Resolve(ReceiverId id)=>new(new(PairId,"Synthetic pair",[Receiver,Second],false,GroupEvidence.ProtocolAdvertisement){Grouping=ReceiverGrouping.AdvertisedPair},[Member(Receiver,"192.0.2.1"),Member(Second,Changed?"192.0.2.9":"192.0.2.2")]);
        private static ReceiverDescriptor Member(ReceiverId id,string address)=>new(id,"Synthetic",[address],ImmutableDictionary<string,ushort>.Empty.Add("_airplay._tcp.local.",7000),ReceiverKind.Unknown,ImmutableDictionary<string,string>.Empty.Add("features","0x0,0x10000").Add("sf","0x8"),DateTimeOffset.UnixEpoch){IdentityEvidence=ReceiverIdentityEvidence.AdvertisedDeviceId};
    }

    private static async Task AuthorizeServer(Stream native, Action beforePair, bool cancel, bool reject=false)
    {
        await HostFrame.WriteAsync(native, 3, "{\"protocol\":1,\"pcmRate\":44100,\"channels\":2,\"bits\":16,\"codec\":\"mf-aac\",\"runtimeQualified\":false}"u8.ToArray(), default);
        var frame = await HostFrame.ReadAsync(native, default); using var request = JsonDocument.Parse(frame.Bytes);
        beforePair(); Assert.Equal("pair", request.RootElement.GetProperty("command").GetProperty("op").GetString());
        Assert.Equal(32, request.RootElement.GetProperty("command").GetProperty("signing_seed").GetArrayLength());
        await Write(native, 4, new { id = 1, state = "pin-required" });
        var pinFrame = await HostFrame.ReadAsync(native, default); using var pin = JsonDocument.Parse(pinFrame.Bytes);
        if (cancel)
        {
            Assert.Equal(JsonValueKind.Null, pin.RootElement.GetProperty("pin").ValueKind);
            await Write(native, 0, new { id = 1, ok = false, error = "pairing-failed" }); return;
        }
        if(reject){await Write(native,9,new{id=1,stage=5,outcome=4,http_status=200,tlv_error=2,transport_issue=0,pin_requested=true,http_auth=true,framing_issue=0,response_protocol=0,response_framing=0,cseq_present=false});await Write(native,0,new{id=1,ok=false,error="pairing-failed"});native.Dispose();return;}
        await Write(native,9,new{id=1,stage=7,outcome=1,http_status=200,tlv_error=(int?)null,transport_issue=0,pin_requested=true,http_auth=true,framing_issue=0,response_protocol=0,response_framing=0,cseq_present=false});
        await Write(native, 5, new { id = 1, peer_id = "synthetic-peer", ltpk = Enumerable.Range(1, 32).ToArray() });
        await Write(native, 0, new { id = 1, ok = true, error = (string?)null });
        var stop = await HostFrame.ReadAsync(native, default); using var stopped = JsonDocument.Parse(stop.Bytes);
        Assert.Equal("stop", stopped.RootElement.GetProperty("command").GetProperty("op").GetString());
        await Write(native, 0, new { id = 2, ok = true, error = (string?)null }); native.Dispose();
    }
    private static Task Write(Stream stream, byte kind, object value) => HostFrame.WriteAsync(stream, kind, JsonSerializer.SerializeToUtf8Bytes(value), default);
    private sealed class Prompt(string? pin) : IReceiverPinPrompt
    { public Task<string?> RequestAsync(string receiverDisplayName, CancellationToken cancellationToken) => Task.FromResult(pin); }
    private sealed class Catalog : IReceiverCatalog
    {
        public bool Changed; public bool UnknownKind;
        public ResolvedReceiver Resolve(ReceiverId logicalReceiver) => new(new(Receiver, "Synthetic receiver", [Receiver], false, GroupEvidence.Unknown) { Grouping = ReceiverGrouping.Single },
            [new ReceiverDescriptor(Receiver, "Synthetic receiver", [Changed?"192.0.2.9":"192.0.2.1"], ImmutableDictionary<string, ushort>.Empty.Add("_airplay._tcp.local.", 7000),
                UnknownKind?ReceiverKind.Unknown:ReceiverKind.Television, ImmutableDictionary<string, string>.Empty.Add("features", "0x0,0x10000").Add("sf", "0x8"), DateTimeOffset.UnixEpoch)]);
    }
    private sealed class Store : IAtomicCredentialStore
    {
        public Dictionary<ReceiverId, byte[]> Data { get; } = [];
        public Action<ReceiverId>? AfterSaveMissing;
        public Task<byte[]?> LoadAsync(ReceiverId receiver, CancellationToken cancellationToken) => Task.FromResult(Data.TryGetValue(receiver, out var bytes) ? bytes.ToArray() : null);
        public Task SaveAsync(ReceiverId receiver, ReadOnlyMemory<byte> secret, CancellationToken cancellationToken) { Data[receiver] = secret.ToArray(); return Task.CompletedTask; }
        public Task<bool> SaveIfMissingAsync(ReceiverId receiver, ReadOnlyMemory<byte> secret, CancellationToken cancellationToken){bool added=Data.TryAdd(receiver,secret.ToArray());if(added)AfterSaveMissing?.Invoke(receiver);return Task.FromResult(added);}
        public Task<bool> IsEmptyAsync(CancellationToken cancellationToken) => Task.FromResult(Data.Count == 0);
        public Task DeleteAsync(ReceiverId receiver, CancellationToken cancellationToken) { Data.Remove(receiver); return Task.CompletedTask; }
    }
    private sealed class State : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "RoomFlow-auth-service-test-" + Guid.NewGuid().ToString("N"));
        public void Dispose() { if (Directory.Exists(Path)) Directory.Delete(Path, true); }
    }
}
