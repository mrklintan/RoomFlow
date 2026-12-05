using System.Text.Json;
using RoomFlow.AirPlay.Runtime;
using RoomFlow.Core;
namespace RoomFlow.Tests;
public sealed class NativeLogicalStateTests
{
    [Fact] public async Task AFailedRoomCannotResurrectOrReplaceAnotherRoomAndAcceptedDelayIsNotApplied()
    {
        var (app,native)=GuardianControlTests.MemoryPipe.Pair();var connection=new NativeHostConnection(app,app);
        connection.ExpectLogicalIds([1,2]); await Hello(native); await connection.Hello.WaitAsync(TimeSpan.FromSeconds(3));
        await State(native,0,[new(1,true,20,1,0,false),new(2,true,25,0,0,true)]);
        await Wait(() => connection.HasLogicalStates);
        Assert.False(connection.LogicalState(1)!.Settled);Assert.Equal(0,connection.LogicalState(1)!.AppliedMilliseconds);
        await State(native,1,[new(1,false,20,1,0,false),new(2,true,25,0,0,true)]);
        await Wait(() => connection.LogicalState(1)?.Active==false);Assert.Equal([2u],connection.ActiveLogicalIds);
        await State(native,2,[new(1,true,20,1,100,true),new(2,true,25,0,0,true)]);
        await Assert.ThrowsAsync<RoomFlowException>(()=>connection.Completion.WaitAsync(TimeSpan.FromSeconds(3)));native.Dispose();
    }
    [Fact] public async Task FailedLogicalControlAckDoesNotBreakOtherRoomsHostConnection()
    {
        var(app,native)=GuardianControlTests.MemoryPipe.Pair();var connection=new NativeHostConnection(app,app);await Hello(native);
        var volume=connection.CallAsync(new{op="volume",logical=1,percent=50},default);_=await HostFrame.ReadAsync(native,default);
        await Write(native,0,new{id=1,ok=false,error="volume-failed"});await Assert.ThrowsAsync<RoomFlowException>(()=>volume);
        var ping=connection.CallAsync(new{op="ping"},default);_=await HostFrame.ReadAsync(native,default);await Write(native,0,new{id=2,ok=true,error=(string?)null});await ping.WaitAsync(TimeSpan.FromSeconds(3));
        connection.BeginStopping();native.Dispose();await connection.Completion.WaitAsync(TimeSpan.FromSeconds(3));
    }
    [Fact] public async Task UnrequestedLogicalStatusCannotInventAnActiveRoom()
    {
        var(app,native)=GuardianControlTests.MemoryPipe.Pair();var connection=new NativeHostConnection(app,app);await Hello(native);
        await State(native,0,[new(1,true,20,0,0,true)]);
        await Assert.ThrowsAsync<RoomFlowException>(()=>connection.Completion.WaitAsync(TimeSpan.FromSeconds(3)));native.Dispose();
    }
    [Theory]
    [InlineData("host-output-timeout", ErrorCode.AudioHostOutputTimeout)]
    [InlineData("capture-worker-failed", ErrorCode.CaptureFailed)]
    [InlineData("engine-terminal-failure", ErrorCode.EngineExited)]
    public async Task TerminalCauseSurvivesSubsequentCalls(string reason, ErrorCode expected)
    {
        var (app, native) = GuardianControlTests.MemoryPipe.Pair();
        using var peer = native;
        var connection = new NativeHostConnection(app, app);
        await Hello(peer);
        await Write(peer, 7, new { error = reason });
        var failure = await Assert.ThrowsAsync<RoomFlowException>(() => connection.Completion.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.Equal(expected, failure.Code);
        var subsequent = await Assert.ThrowsAsync<RoomFlowException>(() => connection.CallAsync(new { op = "ping" }, default));
        Assert.Equal(expected, subsequent.Code);
    }

    private static Task Hello(Stream stream)=>HostFrame.WriteAsync(stream,3,"{\"protocol\":1,\"pcmRate\":44100,\"channels\":2,\"bits\":16,\"codec\":\"mf-aac\",\"runtimeQualified\":false}"u8.ToArray(),default);
    private static Task State(Stream stream,int sequence,HostLogicalState[] states)=>Write(stream,6,new{sequence,groups=states.Select(s=>new{logical=s.Logical,active=s.Active,volume=s.Volume,generation=s.Generation,applied_ms=s.AppliedMilliseconds,settled=s.Settled,input_frames=s.InputFrames,nonzero_samples=s.NonzeroSamples,peak=s.Peak,encoded_units=s.EncodedUnits,sent_units=s.SentUnits,sent_bytes=s.SentBytes,fault=s.Fault})});
    private static Task Write(Stream stream,byte kind,object value)=>HostFrame.WriteAsync(stream,kind,JsonSerializer.SerializeToUtf8Bytes(value),default);
    private static async Task Wait(Func<bool> ready){using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(3));while(!ready())await Task.Delay(5,stop.Token);}
}
