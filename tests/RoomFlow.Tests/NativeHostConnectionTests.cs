using System.Buffers.Binary;
using System.Text.Json;
using RoomFlow.AirPlay.Runtime;
using RoomFlow.Core;

namespace RoomFlow.Tests;

public sealed class NativeHostConnectionTests
{
    private static byte[] Hello => "{\"protocol\":1,\"pcmRate\":44100,\"channels\":2,\"bits\":16,\"codec\":\"mf-aac\",\"runtimeQualified\":false}"u8.ToArray();

    [Fact]
    public async Task ActualCallerBindsCommandAndBinaryPcmAcknowledgementsAndKeepsStereoBytesIntact()
    {
        var (app, native) = GuardianControlTests.MemoryPipe.Pair();
        var connection = new NativeHostConnection(app, app);
        await HostFrame.WriteAsync(native, 3, Hello, default);
        byte[] pcm = new byte[4096];
        for (int i = 0; i < 1024; i++) { BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 4), (short)i); BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 4 + 2), (short)-i); }
        Task call = connection.CallAsync(new { op = "volume", logical = 7, percent = 5 }, default);
        var commandFrame = await HostFrame.ReadAsync(native, default);
        using var command = JsonDocument.Parse(commandFrame.Bytes);
        Assert.Equal((byte)0, commandFrame.Kind); Assert.Equal(1, command.RootElement.GetProperty("id").GetInt64());
        Assert.Equal("volume", command.RootElement.GetProperty("command").GetProperty("op").GetString());
        Assert.Equal(7, command.RootElement.GetProperty("command").GetProperty("logical").GetInt32());
        await Reply(native, 1); await call.WaitAsync(TimeSpan.FromSeconds(3));
        Task audio = connection.SendPcmAsync(2048, pcm, default);
        var block = await HostFrame.ReadAsync(native, default);
        Assert.Equal((byte)1, block.Kind); Assert.Equal(4112, block.Bytes.Length);
        Assert.Equal(2, BinaryPrimitives.ReadInt64LittleEndian(block.Bytes));
        Assert.Equal(2048, BinaryPrimitives.ReadInt64LittleEndian(block.Bytes.AsSpan(8)));
        Assert.Equal(pcm, block.Bytes[16..]);
        await Reply(native, 2); await audio.WaitAsync(TimeSpan.FromSeconds(3));
        connection.BeginStopping(); native.Dispose(); await connection.Completion.WaitAsync(TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task CaptureBeforeStartAckIsDeliveredWithoutFabricatingReadinessOrDroppingChannels()
    {
        var (app, native) = GuardianControlTests.MemoryPipe.Pair(); var connection = new NativeHostConnection(app, app);
        await HostFrame.WriteAsync(native, 3, Hello, default); connection.EnableCapture();
        Task start = connection.CallAsync(new { op = "capture_start" }, default);
        _ = await HostFrame.ReadAsync(native, default);
        byte[] captured = new byte[40]; captured[32] = 1; captured[34] = 2;
        await HostFrame.WriteAsync(native, 2, captured, default);
        await using var frames = connection.Frames(default).GetAsyncEnumerator();
        Assert.True(await frames.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.Equal(0, frames.Current.Sequence); Assert.Equal(0, frames.Current.SamplePosition);
        Assert.Equal(captured[32..], frames.Current.Data.ToArray()); Assert.False(start.IsCompleted);
        await Reply(native, 1); await start.WaitAsync(TimeSpan.FromSeconds(3));
        connection.BeginStopping(); native.Dispose(); await connection.Completion.WaitAsync(TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task MismatchedActualReplyPermanentlyFailsConnectionWithoutAnotherCommand()
    {
        var (app, native) = GuardianControlTests.MemoryPipe.Pair(); var connection = new NativeHostConnection(app, app);
        await HostFrame.WriteAsync(native, 3, Hello, default);
        Task call = connection.CallAsync(new { op = "ping" }, default);
        _ = await HostFrame.ReadAsync(native, default); await Reply(native, 2);
        await Assert.ThrowsAsync<RoomFlowException>(() => call.WaitAsync(TimeSpan.FromSeconds(3)));
        await Assert.ThrowsAsync<RoomFlowException>(() => connection.CallAsync(new { op = "ping" }, default));
        native.Dispose();
    }

    [Fact]
    public async Task FullCaptureQueueFailsInsteadOfOverwritingOlderAudio()
    {
        var (app, native) = GuardianControlTests.MemoryPipe.Pair(); var connection = new NativeHostConnection(app, app);
        await HostFrame.WriteAsync(native, 3, Hello, default); connection.EnableCapture();
        for (long i = 0; i < 33; i++)
        {
            byte[] captured = new byte[36]; BinaryPrimitives.WriteInt64LittleEndian(captured, i); BinaryPrimitives.WriteInt64LittleEndian(captured.AsSpan(8), i);
            await HostFrame.WriteAsync(native, 2, captured, default);
        }
        var error = await Assert.ThrowsAsync<RoomFlowException>(() => connection.Completion.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.Equal(ErrorCode.CaptureFailed, error.Code); native.Dispose();
    }

    [Theory]
    [InlineData("{\"protocol\":1,\"pcmRate\":44100,\"channels\":2,\"bits\":16,\"codec\":\"fdk-aac\",\"runtimeQualified\":false}")]
    [InlineData("{\"protocol\":1,\"protocol\":1,\"pcmRate\":44100,\"channels\":2,\"bits\":16,\"codec\":\"mf-aac\",\"runtimeQualified\":false}")]
    [InlineData("{\"protocol\":1,\"pcmRate\":44100,\"channels\":2,\"bits\":16,\"codec\":\"mf-aac\"}")]
    public async Task InvalidHelloCannotEstablishAReadyHost(string json)
    {
        var (app, native) = GuardianControlTests.MemoryPipe.Pair(); var connection = new NativeHostConnection(app, app);
        await HostFrame.WriteAsync(native, 3, System.Text.Encoding.UTF8.GetBytes(json), default);
        await Assert.ThrowsAsync<RoomFlowException>(() => connection.Hello.WaitAsync(TimeSpan.FromSeconds(3))); native.Dispose();
    }

    private static Task Reply(Stream stream, long id) => HostFrame.WriteAsync(stream, 0, JsonSerializer.SerializeToUtf8Bytes(new { id, ok = true, error = (string?)null }), default);
}
