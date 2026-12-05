using System.Text.Json;
using RoomFlow.AirPlay.Runtime;
using RoomFlow.Application;
using RoomFlow.Core;

namespace RoomFlow.Tests;

public sealed class NativeAudioHostLifecycleTests
{
    [Fact]
    public async Task SharedCaptureEngineAndDisposeSendOneStopAndReapOnceAfterThePipeHasClosed()
    {
        var (app, native) = GuardianControlTests.MemoryPipe.Pair();
        var connection = new NativeHostConnection(app, app);
        int reapCalls = 0, stopRequests = 0;
        var host = new NativeAudioHost(new ReceiverRegistry(), new UnusedCredentials(), connection, () => { reapCalls++; return Task.CompletedTask; });
        Task server = StopServer(native, () => stopRequests++);
        await ((ISystemAudioCapture)host).StopAsync(default);
        await ((IAirPlayEngine)host).StopAsync(default);
        await host.DisposeAsync();
        await server.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(1, stopRequests); Assert.Equal(1, reapCalls);
    }

    [Fact]
    public async Task UnknownOwnerCleanupRetriesOriginalReapWithoutAnotherProtocolStop()
    {
        var (app, native) = GuardianControlTests.MemoryPipe.Pair();
        var connection = new NativeHostConnection(app, app);
        int reapCalls = 0, stopRequests = 0;
        var host = new NativeAudioHost(new ReceiverRegistry(), new UnusedCredentials(), connection, () =>
        {
            reapCalls++;
            return reapCalls == 1 ? Task.FromException(new IOException("Synthetic original owner cleanup still pending.")) : Task.CompletedTask;
        });
        Task server = StopServer(native, () => stopRequests++);
        await Assert.ThrowsAsync<IOException>(() => host.StopAsync(default));
        await host.StopAsync(default); await host.DisposeAsync();
        await server.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(1, stopRequests); Assert.Equal(2, reapCalls);
    }

    private static async Task StopServer(Stream native, Action request)
    {
        await HostFrame.WriteAsync(native, 3,
            "{\"protocol\":1,\"pcmRate\":44100,\"channels\":2,\"bits\":16,\"codec\":\"mf-aac\",\"runtimeQualified\":false}"u8.ToArray(), default);
        var frame = await HostFrame.ReadAsync(native, default);
        using var json = JsonDocument.Parse(frame.Bytes);
        Assert.Equal("stop", json.RootElement.GetProperty("command").GetProperty("op").GetString());
        request();
        await HostFrame.WriteAsync(native, 0,
            JsonSerializer.SerializeToUtf8Bytes(new { id = json.RootElement.GetProperty("id").GetInt64(), ok = true, error = (string?)null }), default);
        native.Dispose();
    }
    private sealed class UnusedCredentials : ICredentialStore
    {
        public Task<byte[]?> LoadAsync(ReceiverId receiver, CancellationToken cancellationToken) => throw new InvalidOperationException("No credential access is allowed in this synthetic cleanup test.");
        public Task SaveAsync(ReceiverId receiver, ReadOnlyMemory<byte> secret, CancellationToken cancellationToken) => throw new InvalidOperationException();
        public Task DeleteAsync(ReceiverId receiver, CancellationToken cancellationToken) => throw new InvalidOperationException();
    }
}
