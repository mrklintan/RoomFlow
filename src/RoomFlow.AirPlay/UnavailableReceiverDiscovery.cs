using System.Runtime.CompilerServices;
using RoomFlow.Core;

namespace RoomFlow.AirPlay;

public sealed class UnavailableReceiverDiscovery : IReceiverDiscovery
{
    public async IAsyncEnumerable<DiscoveryChange> WatchAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.FromException(new RoomFlowException(ErrorCode.DiscoveryUnavailable,
            "Sökning efter mottagare är inte implementerad."));
        yield break;
    }
}
