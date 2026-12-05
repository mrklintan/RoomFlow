using System.Collections.Immutable;
using System.Text.Json;
using RoomFlow.AirPlay.Runtime;
using RoomFlow.Core;
namespace RoomFlow.Tests;
public sealed class NativeHostControlsTests
{
    private static readonly ReceiverId Receiver=new("device:AABBCCDDEEFF");
    [Theory][InlineData(false)][InlineData(true)]
    public async Task DelayAcceptanceWaitsForWorkerStateAndCancellationLeavesAudioConnectionUsable(bool cancel)
    {
        var(app,native)=GuardianControlTests.MemoryPipe.Pair();var connection=new NativeHostConnection(app,app);
        var host=new NativeAudioHost(new Catalog(),new Store(),connection,()=>Task.CompletedTask);
        Task server=Hello(native);await server;
        var prepare=host.PrepareGroupAsync(new SessionRequest([new(Receiver,new(20,100),new(5))]),NativeHostConnection.Format,default);
        var prepared=await Read(native);Assert.Equal(5,prepared.GetProperty("command").GetProperty("groups")[0].GetProperty("delay_ms").GetInt32());await Ack(native,1);await prepare.WaitAsync(TimeSpan.FromSeconds(3));
        using var stop=new CancellationTokenSource();
        var delay=host.SetReceiverDelayAsync(Receiver,new(100),stop.Token);
        var requested=await Read(native);Assert.Equal("delay",requested.GetProperty("command").GetProperty("op").GetString());await Ack(native,2);
        await State(native,0,0,false);Assert.False(delay.IsCompleted);
        if(cancel)
        {
            stop.Cancel();var cancelled=await Read(native);Assert.True(cancelled.GetProperty("command").GetProperty("cancel").GetBoolean());Assert.Equal(1,cancelled.GetProperty("command").GetProperty("generation").GetInt64());await Ack(native,3);
            var result=await delay.WaitAsync(TimeSpan.FromSeconds(3));Assert.Equal(DelayTransitionState.Cancelled,result.Transition);Assert.Equal(0,result.Applied!.Milliseconds);
            var ping=connection.CallAsync(new{op="ping"},default);_=await Read(native);await Ack(native,4);await ping.WaitAsync(TimeSpan.FromSeconds(3));
        }
        else
        {
            await State(native,1,100,true);var result=await delay.WaitAsync(TimeSpan.FromSeconds(3));Assert.Equal(DelayTransitionState.Applied,result.Transition);Assert.Equal(100,result.Applied!.Milliseconds);
        }
        var cleanup=host.DisposeAsync().AsTask();_=await Read(native);await Ack(native,cancel?5:3);native.Dispose();await cleanup.WaitAsync(TimeSpan.FromSeconds(3));
    }
    private static Task Hello(Stream stream)=>HostFrame.WriteAsync(stream,3,"{\"protocol\":1,\"pcmRate\":44100,\"channels\":2,\"bits\":16,\"codec\":\"mf-aac\",\"runtimeQualified\":false}"u8.ToArray(),default);
    private static async Task<JsonElement> Read(Stream stream){var frame=await HostFrame.ReadAsync(stream,default).WaitAsync(TimeSpan.FromSeconds(3));using var document=JsonDocument.Parse(frame.Bytes);return document.RootElement.Clone();}
    private static Task Ack(Stream stream,int id)=>Write(stream,0,new{id,ok=true,error=(string?)null});
    private static Task State(Stream stream,int sequence,int applied,bool settled)=>Write(stream,6,new{sequence,groups=new[]{new{logical=1,active=true,volume=20,generation=1,applied_ms=applied,settled,input_frames=1024,nonzero_samples=10,peak=100,encoded_units=1,sent_units=1,sent_bytes=300,fault=0}}});
    private static Task Write(Stream stream,byte kind,object value)=>HostFrame.WriteAsync(stream,kind,JsonSerializer.SerializeToUtf8Bytes(value),default);
    private sealed class Catalog:IReceiverCatalog
    {
        public ResolvedReceiver Resolve(ReceiverId logicalReceiver)=>new(new(Receiver,"Synthetic",[Receiver],false,GroupEvidence.Unknown){Grouping=ReceiverGrouping.Single},[new ReceiverDescriptor(Receiver,"Synthetic",["192.0.2.1"],ImmutableDictionary<string,ushort>.Empty.Add("_airplay._tcp.local.",7000),ReceiverKind.Television,ImmutableDictionary<string,string>.Empty.Add("features","0x0,0x10300").Add("sf","0x8"),DateTimeOffset.UnixEpoch)]);
    }
    private sealed class Store:ICredentialStore
    {
        public Task<byte[]?> LoadAsync(ReceiverId receiver,CancellationToken token)=>Task.FromResult<byte[]?>(receiver==NativeAudioHost.ControllerCredentialId?JsonSerializer.SerializeToUtf8Bytes(new{controllerId="02:00:00:00:00:01",pairingId=Guid.Empty.ToString("D"),signingSeed=Enumerable.Repeat((byte)1,32).ToArray()}):JsonSerializer.SerializeToUtf8Bytes(new{peerId="synthetic",ltpk=Enumerable.Repeat((byte)2,32).ToArray()}));
        public Task SaveAsync(ReceiverId receiver,ReadOnlyMemory<byte> secret,CancellationToken token)=>throw new InvalidOperationException();
        public Task DeleteAsync(ReceiverId receiver,CancellationToken token)=>throw new InvalidOperationException();
    }
}
