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
    public bool QueryLimitReached { get; init; }
    public long QueryBatches { get; init; }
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
            DateTimeOffset nextInterfaceCheck = DateTimeOffset.MinValue;
            var planner = new MdnsQueryPlanner();
            long revision = long.MinValue, invalid = 0, queries = 0, sent = 0;
            // RFC 6762 section 5.2: stagger initial browsing across clients starting together.
            await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(20, 121)), cancellationToken).ConfigureAwait(false);
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
            do
            {
                DateTimeOffset now = DateTimeOffset.UtcNow;
                if (now >= nextInterfaceCheck)
                {
                    transport.RefreshInterfaces(cancellationToken);
                    nextInterfaceCheck = now.AddSeconds(1);
                    if (transport.Status.NetworkRevision != revision)
                    {
                        // Same adapter index may now refer to a different LAN; never suppress using old-network answers.
                        planner.ObserveNetwork(cache, transport.Status.NetworkRevision); revision = transport.Status.NetworkRevision;
                    }
                }
                foreach (var packet in transport.Drain(256))
                {
                    if (packet.NetworkRevision != revision) continue;
                    if (packet.Bytes.Length >= 12 && (packet.Bytes[2] & 0x80) == 0) { queries++; continue; }
                    if (DnsProtocol.TryRead(packet.Bytes, out var records)) cache.Apply(packet.InterfaceIndex, records, now);
                    else invalid++;
                }
                var status = transport.Status;
                cache.RetainInterfaces(status.ActiveInterfaces);
                foreach (var batch in planner.Plan(cache, now, status.ActiveInterfaces, status.NetworkRevision))
                {
                    await transport.QueryAsync(batch, cancellationToken).ConfigureAwait(false); sent++;
                }
                var observed = ReceiverProjection.Build(cache.Advertisements(now)).ToDictionary(r => r.Id);
                Volatile.Write(ref _statistics, new(status.JoinedInterfaces, status.Received, status.Dropped, status.Errors, invalid, cache.CapacityDrops, cache.Count)
                { IgnoredQueries = queries, AdvertisementLimitReached = cache.AdvertisementLimitReached,
                    QueryLimitReached = planner.LimitReached, QueryBatches = sent });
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
