using System.Collections.Immutable;

namespace RoomFlow.AirPlay.Discovery;

public sealed record DnsQueryBatch(int InterfaceIndex, ImmutableArray<DnsQuestion> Questions, ImmutableArray<DnsRecord> KnownAnswers);

/// <summary>RFC 6762 continuous browsing, bounded retries and 80/85/90/95 percent TTL renewal.</summary>
public sealed class MdnsQueryPlanner(Func<double>? jitter = null)
{
    private sealed record Retry(DateTimeOffset Next, double IntervalSeconds);
    private sealed record Renewal(DateTimeOffset Seen, DateTimeOffset Expires, int Step, double Jitter);
    private readonly Dictionary<string, Retry> _retries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Renewal> _renewals = new(StringComparer.Ordinal);
    private long _revision = long.MinValue;
    private readonly Func<double> _jitter = jitter ?? Random.Shared.NextDouble;
    public int ScheduledCount => _retries.Count + _renewals.Count;
    public bool LimitReached { get; private set; }
    public void Reset() { _retries.Clear(); _renewals.Clear(); }
    public void ObserveNetwork(DiscoveryCache cache, long revision)
    {
        if (revision == _revision) return;
        if (_revision != long.MinValue) cache.Clear();
        Reset(); _revision = revision;
    }
    private static string QuestionKey(int nic, DnsQuestion q) => $"{nic}:{q.Name.Key}:{(ushort)q.Type}";
    private static string RecordKey(CachedDnsRecord r) => $"{r.InterfaceIndex}:{r.Record.Name.Key}:{(ushort)r.Record.Type}:{r.Record.DataKey}";

    public ImmutableArray<DnsQueryBatch> Plan(DiscoveryCache cache, DateTimeOffset now, ImmutableArray<int> interfaces, long revision)
    {
        ObserveNetwork(cache, revision);
        cache.RetainInterfaces(interfaces);
        LimitReached = interfaces.Length > 16;
        var cached = cache.Snapshot(now);
        var recordKeys = cached.Select(RecordKey).ToHashSet(StringComparer.Ordinal);
        foreach (string key in _renewals.Keys.Where(k => !recordKeys.Contains(k)).ToArray()) _renewals.Remove(key);
        var wanted = new HashSet<string>(StringComparer.Ordinal);
        var batches = ImmutableArray.CreateBuilder<DnsQueryBatch>();
        foreach (int nic in interfaces.Distinct().Order().Take(16))
        {
            foreach (var q in cache.Questions(now, nic)) // <= 256 dependencies per interface
            {
                string key = QuestionKey(nic, q); wanted.Add(key);
                var matches = cached.Where(r => r.InterfaceIndex == nic && r.Record.Type == q.Type && r.Record.Name.Key == q.Name.Key).ToArray();
                bool browseOrMissing = q.Type == DnsType.Ptr || matches.Length == 0;
                if (browseOrMissing && !_retries.ContainsKey(key)) _retries[key] = new(now, 1);
                if (!browseOrMissing) _retries.Remove(key);
                bool retryDue = _retries.TryGetValue(key, out var retry) && now >= retry.Next;
                var renewDue = new List<string>();
                foreach (var rr in matches)
                {
                    string rrKey = RecordKey(rr);
                    if (!_renewals.TryGetValue(rrKey, out var schedule) || schedule.Seen != rr.Seen || schedule.Expires != rr.Expires)
                        _renewals[rrKey] = schedule = new(rr.Seen, rr.Expires, 0, Math.Clamp(_jitter(), 0, 1) * .02);
                    double fraction = .8 + .05 * schedule.Step + schedule.Jitter;
                    if (schedule.Step < 4 && now >= schedule.Seen + (schedule.Expires - schedule.Seen) * fraction) renewDue.Add(rrKey);
                }
                if (!retryDue && renewDue.Count == 0) continue;
                if (batches.Count >= 256) { LimitReached = true; continue; }
                if (retryDue)
                {
                    _retries[key] = new(now.AddSeconds(retry!.IntervalSeconds), Math.Min(3600, retry.IntervalSeconds * 2));
                }
                foreach (string rrKey in renewDue)
                {
                    var schedule = _renewals[rrKey];
                    int step = schedule.Step + 1;
                    while (step < 4 && now >= schedule.Seen + (schedule.Expires - schedule.Seen) * (.8 + .05 * step + schedule.Jitter)) step++;
                    _renewals[rrKey] = schedule with { Step = step };
                }
                var answers = matches.Where(r => (r.Expires - now).TotalSeconds >= r.Record.Ttl / 2d)
                    .Select(r => r.Record with { Ttl = (uint)Math.Floor((r.Expires - now).TotalSeconds), CacheFlush = false }).ToImmutableArray();
                batches.Add(new(nic, [q], answers));
            }
        }
        foreach (string key in _retries.Keys.Where(k => !wanted.Contains(k)).ToArray()) _retries.Remove(key);
        return batches.ToImmutable();
    }
}
