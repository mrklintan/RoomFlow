using System.Runtime.CompilerServices;
using RoomFlow.Core;

namespace RoomFlow.AirPlay;

public sealed class UnavailableReceiverDiscovery : IReceiverDiscovery
{
    public async IAsyncEnumerable<DiscoveryChange> WatchAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.FromException(new RoomFlowException(ErrorCode.DiscoveryUnavailable,
            "Receiver discovery is not implemented."));
        yield break;
    }
}
