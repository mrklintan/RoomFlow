using System.Text.Json;
using RoomFlow.AirPlay.Runtime;
using RoomFlow.Core;

namespace RoomFlow.Tests;

public sealed class NativeAuthorizationProtocolTests
{
    [Fact]
    public async Task ExplicitAuthorizationAnswersMatchingPinChallengeAndReturnsOnlyVerifiedPeerBeforeAck()
    {
        var (app, native) = GuardianControlTests.MemoryPipe.Pair(); var connection = new NativeHostConnection(app, app);
        await Hello(native);
        int prompts = 0;
        Task<HostPeerAuthorization> pair = connection.PairAsync(new { op = "pair", address = "synthetic-address" }, _ =>
        { prompts++; return Task.FromResult<string?>("1234"); }, default);
        var request = await HostFrame.ReadAsync(native, default);
        using var command = JsonDocument.Parse(request.Bytes);
        Assert.Equal("pair", command.RootElement.GetProperty("command").GetProperty("op").GetString());
        await Write(native, 4, new { id = 1, state = "pin-required" });
        var reply = await HostFrame.ReadAsync(native, default);
        using var pin = JsonDocument.Parse(reply.Bytes);
        Assert.Equal((byte)4, reply.Kind); Assert.Equal(1, pin.RootElement.GetProperty("id").GetInt64()); Assert.Equal("1234", pin.RootElement.GetProperty("pin").GetString());
        Assert.False(pair.IsCompleted);
        await Write(native, 5, new { id = 1, peer_id = "synthetic-peer", ltpk = Enumerable.Range(1, 32).ToArray() });
        Assert.False(pair.IsCompleted);
        await Write(native, 0, new { id = 1, ok = true, error = (string?)null });
        var peer = await pair.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(1, prompts); Assert.Equal("synthetic-peer", peer.PeerId); Assert.Equal(Enumerable.Range(1, 32).Select(v => (byte)v), peer.Ltpk);
        connection.BeginStopping(); native.Dispose(); await connection.Completion.WaitAsync(TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task CancellingPinSendsNullAndNeverTreatsTheAuthorizationAsSuccessful()
    {
        var (app, native) = GuardianControlTests.MemoryPipe.Pair(); var connection = new NativeHostConnection(app, app); await Hello(native);
        Task<HostPeerAuthorization> pair = connection.PairAsync(new { op = "pair" }, _ => Task.FromResult<string?>(null), default);
        _ = await HostFrame.ReadAsync(native, default); await Write(native, 4, new { id = 1, state = "pin-required" });
        var frame = await HostFrame.ReadAsync(native, default); using var pin = JsonDocument.Parse(frame.Bytes);
        Assert.Equal(JsonValueKind.Null, pin.RootElement.GetProperty("pin").ValueKind);
        await Write(native, 0, new { id = 1, ok = false, error = "pairing-failed" });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pair.WaitAsync(TimeSpan.FromSeconds(3))); native.Dispose();
    }

    [Fact]
    public async Task UnrequestedPinChallengeCannotPromptDuringAnOrdinaryHostCommand()
    {
        var (app, native) = GuardianControlTests.MemoryPipe.Pair(); var connection = new NativeHostConnection(app, app); await Hello(native);
        Task ping = connection.CallAsync(new { op = "ping" }, default); _ = await HostFrame.ReadAsync(native, default);
        await Write(native, 4, new { id = 1, state = "pin-required" });
        await Assert.ThrowsAsync<RoomFlowException>(() => ping.WaitAsync(TimeSpan.FromSeconds(3))); native.Dispose();
    }

    [Theory]
    [InlineData(2, 32)]
    [InlineData(1, 31)]
    public async Task PeerIdentityResponseMustMatchThisAuthorizationAndExactKeySize(int id, int keySize)
    {
        var (app, native) = GuardianControlTests.MemoryPipe.Pair(); var connection = new NativeHostConnection(app, app); await Hello(native);
        var pair = connection.PairAsync(new { op = "pair" }, _ => Task.FromResult<string?>("1234"), default);
        _ = await HostFrame.ReadAsync(native, default); await Write(native, 4, new { id = 1, state = "pin-required" });
        _ = await HostFrame.ReadAsync(native, default); await Write(native, 5, new { id, peer_id = "synthetic-peer", ltpk = Enumerable.Range(1, keySize).ToArray() });
        await Assert.ThrowsAsync<RoomFlowException>(() => pair.WaitAsync(TimeSpan.FromSeconds(3))); native.Dispose();
    }

    [Fact]
    public async Task AckWithoutVerifiedPeerCannotPersistAnAuthorization()
    {
        var (app, native) = GuardianControlTests.MemoryPipe.Pair(); var connection = new NativeHostConnection(app, app); await Hello(native);
        var pair = connection.PairAsync(new { op = "pair" }, _ => Task.FromResult<string?>("1234"), default);
        _ = await HostFrame.ReadAsync(native, default); await Write(native, 4, new { id = 1, state = "pin-required" });
        _ = await HostFrame.ReadAsync(native, default); await Write(native, 0, new { id = 1, ok = true, error = (string?)null });
        await Assert.ThrowsAsync<RoomFlowException>(() => pair.WaitAsync(TimeSpan.FromSeconds(3))); native.Dispose();
    }
    private static Task Hello(Stream stream) => HostFrame.WriteAsync(stream, 3,
        "{\"protocol\":1,\"pcmRate\":44100,\"channels\":2,\"bits\":16,\"codec\":\"mf-aac\",\"runtimeQualified\":false}"u8.ToArray(), default);
    private static Task Write(Stream stream, byte kind, object value) => HostFrame.WriteAsync(stream, kind, JsonSerializer.SerializeToUtf8Bytes(value), default);
}
