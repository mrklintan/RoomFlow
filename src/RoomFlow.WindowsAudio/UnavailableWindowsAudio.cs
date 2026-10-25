using System.Runtime.CompilerServices;
using RoomFlow.Core;

namespace RoomFlow.WindowsAudio;

public sealed class UnavailableSystemAudioCapture : ISystemAudioCapture
{
    public async IAsyncEnumerable<AudioFrame> StartAsync(string endpointId, AudioFormat format,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.FromException(new RoomFlowException(ErrorCode.CaptureFailed, "Systemljudsfångst är inte implementerad."));
        yield break;
    }
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

public sealed class UnavailableAudioRouting : IAudioRouting
{
    private static RoomFlowException Missing() => new(ErrorCode.RoutingFailed, "Ljudroutning är inte implementerad.");
    public Task<RoutingLease> PrepareAsync(CancellationToken cancellationToken) => Task.FromException<RoutingLease>(Missing());
    public Task CommitAsync(RoutingLease lease, CancellationToken cancellationToken) => Task.FromException(Missing());
    public Task RestoreAsync(RoutingLease lease, CancellationToken cancellationToken) => Task.FromException(Missing());
    public Task RecoverAsync(CancellationToken cancellationToken) => Task.FromException(Missing());
}
