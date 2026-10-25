using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json;
using RoomFlow.Core;

namespace RoomFlow.AirPlay.Discovery;

public sealed record DiscoveryStatistics(int JoinedInterfaces, long Received, long Dropped, long TransportErrors,
    long InvalidDatagrams, long CacheCapacityDrops, int CachedRecords)
{
    public long IgnoredQueries { get; init; }
    public bool AdvertisementLimitReached { get; init; }
}

public sealed class MdnsReceiverDiscovery(Func<IMdnsTransport>? transportFactory = null) : IReceiverDiscovery
{
    private int _watching;
    private DiscoveryStatistics _statistics = new(0, 0, 0, 0, 0, 0, 0);
    public DiscoveryStatistics Statistics => Volatile.Read(ref _statistics);

    public async IAsyncEnumerable<DiscoveryChange> WatchAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Interlocked.Exchange(ref _watching, 1) != 0) throw new InvalidOperationException("A discovery instance has one consumer.");
        try
        {
            await using var transport = transportFactory?.Invoke() ?? new MdnsTransport();
            var cache = new DiscoveryCache();
            var previous = new Dictionary<ReceiverId, ReceiverDescriptor>();
            DateTimeOffset nextQuery = DateTimeOffset.MinValue;
            long invalid = 0, queries = 0;
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
            do
            {
                DateTimeOffset now = DateTimeOffset.UtcNow;
                foreach (var packet in transport.Drain(256))
                {
                    if (packet.Bytes.Length >= 12 && (packet.Bytes[2] & 0x80) == 0) { queries++; continue; }
                    if (DnsProtocol.TryRead(packet.Bytes, out var records)) cache.Apply(packet.InterfaceIndex, records, now);
                    else invalid++;
                }
                if (now >= nextQuery)
                {
                    await transport.QueryAsync(cache.Questions(now), cancellationToken).ConfigureAwait(false);
                    nextQuery = now.AddSeconds(3);
                }
                var status = transport.Status;
                cache.RetainInterfaces(status.ActiveInterfaces);
                var observed = ReceiverProjection.Build(cache.Advertisements(now)).ToDictionary(r => r.Id);
                Volatile.Write(ref _statistics, new(status.JoinedInterfaces, status.Received, status.Dropped, status.Errors, invalid, cache.CapacityDrops, cache.Count)
                { IgnoredQueries = queries, AdvertisementLimitReached = cache.AdvertisementLimitReached });
                foreach (var removed in previous.Keys.Except(observed.Keys)) yield return new(DiscoveryChangeKind.Removed, previous[removed]);
                foreach (var (id, receiver) in observed)
                {
                    if (!previous.TryGetValue(id, out var before)) yield return new(DiscoveryChangeKind.Added, receiver);
                    else if (JsonSerializer.Serialize(before) != JsonSerializer.Serialize(receiver)) yield return new(DiscoveryChangeKind.Updated, receiver);
                }
                previous = observed;
            } while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false));
        }
        finally { Volatile.Write(ref _watching, 0); }
    }
}
