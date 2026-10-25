using System.Runtime.CompilerServices;
using RoomFlow.Core;

namespace RoomFlow.WindowsAudio;

public sealed class UnavailableSystemAudioCapture : ISystemAudioCapture
{
    public async IAsyncEnumerable<AudioFrame> StartAsync(string endpointId, AudioFormat format,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.FromException(new RoomFlowException(ErrorCode.CaptureFailed, "System audio capture is not implemented."));
        yield break;
    }
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

public sealed class UnavailableAudioRouting : IAudioRouting
{
    private static RoomFlowException Missing() => new(ErrorCode.RoutingFailed, "Audio routing is not implemented.");
    public Task<RoutingLease> PrepareAsync(CancellationToken cancellationToken) => Task.FromException<RoutingLease>(Missing());
    public Task CommitAsync(RoutingLease lease, CancellationToken cancellationToken) => Task.FromException(Missing());
    public Task RestoreAsync(RoutingLease lease, CancellationToken cancellationToken) => Task.FromException(Missing());
    public Task RecoverAsync(CancellationToken cancellationToken) => Task.FromException(Missing());
}
