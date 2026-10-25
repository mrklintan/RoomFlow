using System.Collections.Immutable;
using RoomFlow.Core;

namespace RoomFlow.AirPlay.Discovery;

public sealed record CachedDnsRecord(int InterfaceIndex, DnsRecord Record, DateTimeOffset Seen, DateTimeOffset Expires);

/// <summary>Interface-scoped DNS RR cache, never a list of presumed speakers.</summary>
public sealed class DiscoveryCache
{
    public const int MaximumCachedRecords = 2048;
    private sealed record Entry(int Interface, DnsRecord Record, DateTimeOffset Seen, DateTimeOffset Expires);
    private readonly Dictionary<string, Entry> _records = new(StringComparer.Ordinal);
    public int Count => _records.Count;
    public long CapacityDrops { get; private set; }
    public bool AdvertisementLimitReached { get; private set; }
    public void Clear() => _records.Clear();
    public ImmutableArray<CachedDnsRecord> Snapshot(DateTimeOffset now)
    {
        Expire(now);
        return _records.Values.Select(e => new CachedDnsRecord(e.Interface, e.Record, e.Seen, e.Expires)).ToImmutableArray();
    }
    public void RetainInterfaces(ImmutableArray<int> active)
    {
        foreach (var pair in _records.Where(p => !active.Contains(p.Value.Interface)).ToArray()) _records.Remove(pair.Key);
    }

    private static string Key(int nic, DnsRecord r) => $"{nic}:{r.Name.Key}:{(ushort)r.Type}:{r.DataKey}";
    public void Apply(int interfaceIndex, ImmutableArray<DnsRecord> records, DateTimeOffset now)
    {
        Expire(now);
        var incoming = records.Select(r => Key(interfaceIndex, r)).ToHashSet(StringComparer.Ordinal);
        // RFC 6762 §10.2: one-second grace avoids flushing sibling records in another packet.
        foreach (var record in records.Where(r => r.CacheFlush && r.Type != DnsType.Ptr && r.Ttl > 0))
        {
            foreach (var pair in _records.ToArray())
            {
                var old = pair.Value;
                if (old.Interface == interfaceIndex && old.Record.Name.Key == record.Name.Key &&
                    old.Record.Type == record.Type && !incoming.Contains(pair.Key) && old.Seen < now.AddSeconds(-1))
                    _records[pair.Key] = old with { Expires = Min(old.Expires, now.AddSeconds(1)) };
            }
        }
        foreach (var record in records)
        {
            string key = Key(interfaceIndex, record);
            if (record.Ttl == 0)
            {
                if (_records.TryGetValue(key, out var old)) _records[key] = old with { Expires = Min(old.Expires, now.AddSeconds(1)) };
                continue;
            }
            if (!_records.ContainsKey(key) && _records.Count >= MaximumCachedRecords) { CapacityDrops++; continue; }
            _records[key] = new(interfaceIndex, record, now, now.AddSeconds(Math.Min(record.Ttl, 86400u)));
        }
    }

    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;
    public void Expire(DateTimeOffset now)
    {
        foreach (var pair in _records.Where(p => p.Value.Expires <= now).ToArray()) _records.Remove(pair.Key);
    }

    private IEnumerable<Entry> Find(int nic, DnsName name, DnsType type) => _records.Values.Where(
        e => e.Interface == nic && e.Record.Name.Key == name.Key && e.Record.Type == type);
    private IEnumerable<Entry> Services => _records.Values.Where(e => e.Record.Type == DnsType.Ptr &&
        (e.Record.Name.Key == DnsProtocol.AirPlay.Key || e.Record.Name.Key == DnsProtocol.Raop.Key));

    public ImmutableArray<ServiceAdvertisement> Advertisements(DateTimeOffset now)
    {
        AdvertisementLimitReached = false;
        Expire(now);
        var result = ImmutableArray.CreateBuilder<ServiceAdvertisement>();
        foreach (var ptr in Services)
        {
            var instance = ptr.Record.Target!;
            if (instance.Labels.Length != 4 || new DnsName(instance.Labels.RemoveAt(0)).Key != ptr.Record.Name.Key) continue;
            foreach (var srv in Find(ptr.Interface, instance, DnsType.Srv))
            {
                if (srv.Record.Port == 0 || srv.Record.Target!.Labels.IsEmpty) continue;
                // Conflicting SRV/TXT records are preserved as separate observations, not silently guessed.
                var texts = Find(ptr.Interface, instance, DnsType.Txt).ToArray();
                if (texts.Length == 0) continue;
                var addresses = Find(ptr.Interface, srv.Record.Target, DnsType.A)
                    .Concat(Find(ptr.Interface, srv.Record.Target, DnsType.Aaaa)).ToArray();
                if (addresses.Length == 0) continue;
                foreach (var txt in texts)
                {
                    var seen = new[] { ptr.Seen, srv.Seen, txt.Seen }.Max();
                    var expires = new[] { ptr.Expires, srv.Expires, txt.Expires }.Concat(addresses.Select(a => a.Expires)).Min();
                    var ips = addresses.Select(a =>
                    {
                        var ip = a.Record.Address!;
                        return ip.IsIPv6LinkLocal ? new System.Net.IPAddress(ip.GetAddressBytes(), ptr.Interface).ToString() : ip.ToString();
                    }).Distinct().Order(StringComparer.Ordinal).ToImmutableArray();
                    result.Add(new(ptr.Record.Name.Value, instance.Value, srv.Record.Target.Value, ptr.Interface,
                        srv.Record.Port, ips, txt.Record.Text!, seen, expires));
                    if (result.Count >= 256) { AdvertisementLimitReached = true; return result.ToImmutable(); }
                }
            }
        }
        return result.ToImmutable();
    }

    public ImmutableArray<DnsQuestion> Questions(DateTimeOffset now, int? interfaceIndex = null)
    {
        Expire(now);
        var result = new Dictionary<string, DnsQuestion>(StringComparer.Ordinal);
        void Add(DnsName name, DnsType type) => result.TryAdd(name.Key + ":" + type, new(name, type));
        Add(DnsProtocol.AirPlay, DnsType.Ptr); Add(DnsProtocol.Raop, DnsType.Ptr);
        foreach (var service in Services.Where(s => interfaceIndex is null || s.Interface == interfaceIndex).Take(64))
        {
            var instance = service.Record.Target!;
            // These are dependencies, not a send schedule. MdnsQueryPlanner applies backoff and TTL.
            Add(instance, DnsType.Srv); Add(instance, DnsType.Txt);
            foreach (var srv in Find(service.Interface, instance, DnsType.Srv))
            {
                Add(srv.Record.Target!, DnsType.A); Add(srv.Record.Target!, DnsType.Aaaa);
            }
        }
        return result.Values.Take(256).ToImmutableArray();
    }
}
