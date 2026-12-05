using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using RoomFlow.AirPlay.Runtime;
using RoomFlow.Application;
using RoomFlow.Core;
namespace RoomFlow.Tests;

public sealed class PacketClockDiagnosticsTests
{
    [Fact]
    public async Task ActualNativePacketFrameSurvivesStrictReaderAndAnonymousExportWithoutQualifyingClock()
    {
        var (app,native)=GuardianControlTests.MemoryPipe.Pair();
        var connection=new NativeHostConnection(app,app);
        connection.ExpectLogicalIds([1],new Dictionary<uint,int>{{1,1}});
        await Hello(native);
        Task call=connection.CallPrepareAsync(new{op="prepare"},default,TimeSpan.FromSeconds(2));
        _=await HostFrame.ReadAsync(native,default);
        await native.WriteAsync(Fixture());
        await HostFrame.WriteAsync(native,0,JsonSerializer.SerializeToUtf8Bytes(new{id=1,ok=false,error="receiver-clock-unqualified"}),default);
        await Assert.ThrowsAsync<RoomFlowException>(()=>call);
        var member=Assert.Single(connection.ClockState(1));
        Assert.False(member.Qualified);Assert.Equal(ReceiverTimingRole.Unqualified,member.TimingRole);
        Assert.Equal(0,member.ProbeAnswered);Assert.Equal(0,member.Samples);
        Assert.Equal(new PtpPacketTelemetry(9,2,3,5,2,1,1,4,1,3),member.Packets);
        var diagnostics=new SanitizedDiagnostics();
        diagnostics.Update(SessionSnapshot.Initial,[new(false,0,0,false,0,0,0,0,0,0,0,[member])]);
        using var export=new MemoryStream();await diagnostics.ExportSanitizedAsync(export,default);
        using var json=JsonDocument.Parse(export.ToArray());
        var clock=json.RootElement.GetProperty("rooms")[0].GetProperty("preparationClock")[0];
        Assert.Equal(9,clock.GetProperty("packetObservation").GetProperty("TxCycles").GetInt32());
        Assert.False(clock.GetProperty("qualified").GetBoolean());
        string text=Encoding.UTF8.GetString(export.ToArray());Assert.DoesNotContain("192.0.2",text);Assert.DoesNotContain("device:",text);
        native.Dispose();
    }

    [Theory]
    [InlineData("tx_cycles",-1)]
    [InlineData("tx_failed_cycles",10)]
    [InlineData("probe_responses",5)]
    [InlineData("unexpected",1)]
    public async Task InvalidOrUnknownPacketScalarsFailClosed(string key,int value)
    {
        var frame=await HostFrame.ReadAsync(new MemoryStream(Fixture()),default);
        var json=JsonNode.Parse(frame.Bytes)!;json["members"]![0]!["packets"]![key]=value;
        var(app,native)=GuardianControlTests.MemoryPipe.Pair();var connection=new NativeHostConnection(app,app);
        connection.ExpectLogicalIds([1],new Dictionary<uint,int>{{1,1}});await Hello(native);
        Task call=connection.CallPrepareAsync(new{op="prepare"},default,TimeSpan.FromSeconds(2));_=await HostFrame.ReadAsync(native,default);
        await HostFrame.WriteAsync(native,8,Encoding.UTF8.GetBytes(json.ToJsonString()),default);
        var error=await Assert.ThrowsAnyAsync<Exception>(()=>call.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.IsNotType<TimeoutException>(error);
        Assert.True(connection.ClockState(1).IsDefaultOrEmpty);native.Dispose();
    }

    private static byte[] Fixture()=>Convert.FromHexString(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"fixtures","native-packet-clock-33.hex")));
    private static Task Hello(Stream stream)=>HostFrame.WriteAsync(stream,3,"{\"protocol\":1,\"pcmRate\":44100,\"channels\":2,\"bits\":16,\"codec\":\"mf-aac\",\"runtimeQualified\":false}"u8.ToArray(),default);
}
