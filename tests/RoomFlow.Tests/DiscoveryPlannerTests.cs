using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using RoomFlow.AirPlay.Discovery;

namespace RoomFlow.Tests;

public sealed class DiscoveryPlannerTests
{
    private static readonly DateTimeOffset Epoch = DateTimeOffset.UnixEpoch;
    private static readonly DnsName Instance = DnsName.ParseConstant("Test._airplay._tcp.local.");
    private static readonly DnsName Host = DnsName.ParseConstant("test.local.");
    private static ImmutableArray<DnsRecord> Bundle(uint ttl = 120) =>
    [
        new(DnsProtocol.AirPlay, DnsType.Ptr, ttl, false, "ptr", Target: Instance),
        new(Instance, DnsType.Srv, ttl, true, "srv", Target: Host, Port: 7000),
        new(Instance, DnsType.Txt, ttl, true, "txt", Text: ImmutableDictionary<string, string>.Empty.Add("model", "synthetic")),
        new(Host, DnsType.A, ttl, true, "a", Address: IPAddress.Parse("192.0.2.1"))
    ];
    [Fact]
    public void R01_UnansweredBrowserUsesExponentialIntervals()
    {
        var planner = new MdnsQueryPlanner(() => 0); var cache = new DiscoveryCache();
        var times = new List<int>();
        for (int seconds = 0; seconds <= 64; seconds++)
            if (planner.Plan(cache, Epoch.AddSeconds(seconds), [1], 1).Any(b => b.Questions.Any(q => q.Name.Key == DnsProtocol.AirPlay.Key))) times.Add(seconds);
        Assert.Equal(new[] { 0, 1, 3, 7, 15, 31, 63 }, times);
        Assert.Equal(2, planner.ScheduledCount);
    }
    [Fact]
    public void R01_FreshAnswersSuppressDependencyQueriesAndCarryRemainingTtl()
    {
        var planner = new MdnsQueryPlanner(() => 0); var cache = new DiscoveryCache(); cache.Apply(1, Bundle(), Epoch);
        var batch = Assert.Single(planner.Plan(cache, Epoch.AddSeconds(3), [1], 1), b => b.Questions[0].Name.Key == DnsProtocol.AirPlay.Key);
        var known = Assert.Single(batch.KnownAnswers); Assert.Equal(117u, known.Ttl); Assert.False(known.CacheFlush);
        var packets = DnsProtocol.QueryPackets(batch.Questions, batch.KnownAnswers);
        byte[] packet = Assert.Single(packets);
        Assert.Equal(1, BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(6)));
        var again = planner.Plan(cache, Epoch.AddSeconds(4), [1], 1);
        Assert.DoesNotContain(again, b => b.Questions[0].Type is DnsType.Srv or DnsType.Txt or DnsType.A);
    }
    [Fact]
    public void R01_RenewsAtTtlFractionsAndRefreshResetsRenewal()
    {
        var planner = new MdnsQueryPlanner(() => 0); var cache = new DiscoveryCache(); cache.Apply(1, Bundle(), Epoch);
        planner.Plan(cache, Epoch, [1], 1);
        Assert.DoesNotContain(planner.Plan(cache, Epoch.AddSeconds(95), [1], 1), b => b.Questions[0].Type == DnsType.Srv);
        var renew = Assert.Single(planner.Plan(cache, Epoch.AddSeconds(96), [1], 1), b => b.Questions[0].Type == DnsType.Srv);
        Assert.Empty(renew.KnownAnswers); // < half TTL: do not suppress the requested refresh.
        Assert.DoesNotContain(planner.Plan(cache, Epoch.AddSeconds(97), [1], 1), b => b.Questions[0].Type == DnsType.Srv);
        Assert.Contains(planner.Plan(cache, Epoch.AddSeconds(102), [1], 1), b => b.Questions[0].Type == DnsType.Srv);
        cache.Apply(1, Bundle(), Epoch.AddSeconds(103));
        Assert.DoesNotContain(planner.Plan(cache, Epoch.AddSeconds(108), [1], 1), b => b.Questions[0].Type == DnsType.Srv);
    }
    [Fact]
    public void R01_InterfacePollingDoesNotSendAndChangedNetworkRestartsDiscovery()
    {
        var planner = new MdnsQueryPlanner(() => 0); var cache = new DiscoveryCache(); cache.Apply(1, Bundle(), Epoch);
        planner.Plan(cache, Epoch, [1], 1);
        Assert.Empty(planner.Plan(cache, Epoch.AddMilliseconds(500), [1], 1));
        var changed = planner.Plan(cache, Epoch.AddMilliseconds(600), [2], 2);
        Assert.Equal(2, changed.Length); Assert.All(changed, b => { Assert.Equal(2, b.InterfaceIndex); Assert.Empty(b.KnownAnswers); });
        Assert.Empty(cache.Snapshot(Epoch.AddMilliseconds(600)));
        Assert.Empty(planner.Plan(cache, Epoch.AddSeconds(1), [], 3));
        Assert.Equal(0, planner.ScheduledCount);
    }
    [Fact]
    public void R01_KnownAnswerWirePreservesBinaryTxtAndSrvFields()
    {
        var answers = Bundle().Select(r => r.Type switch
        {
            DnsType.Txt => r with { TxtWire = [4, 120, 61, 255, 254] },
            DnsType.Srv => r with { Priority = 7, Weight = 11 }, _ => r
        }).ToImmutableArray();
        byte[] query = Assert.Single(DnsProtocol.QueryPackets([new(Instance, DnsType.Txt)], answers));
        query[2] = 0x84; // Feed answer section through the response reader.
        Assert.True(DnsProtocol.TryRead(query, out var read));
        Assert.Equal(new byte[] { 4, 120, 61, 255, 254 }, read.Single(r => r.Type == DnsType.Txt).TxtWire);
        var srv = read.Single(r => r.Type == DnsType.Srv); Assert.Equal(7, srv.Priority); Assert.Equal(11, srv.Weight);
        Assert.All(read, r => Assert.False(r.CacheFlush));
    }
    [Fact]
    public void R01_LongKnownAnswerListUsesBoundedContinuationPackets()
    {
        var records = Enumerable.Range(0, 200).Select(i => new DnsRecord(DnsProtocol.AirPlay, DnsType.Ptr, 100, false, i.ToString(),
            Target: new DnsName([new string('a', 60) + i.ToString("D3"), "_airplay", "_tcp", "local"])));
        var packets = DnsProtocol.QueryPackets([new(DnsProtocol.AirPlay, DnsType.Ptr)], records);
        Assert.True(packets.Length > 1);
        int total = 0;
        for (int i = 0; i < packets.Length; i++)
        {
            Assert.InRange(packets[i].Length, 12, DnsProtocol.MaximumDatagramBytes);
            Assert.Equal(i < packets.Length - 1, (packets[i][2] & 2) != 0);
            Assert.Equal(i == 0 ? 1 : 0, BinaryPrimitives.ReadUInt16BigEndian(packets[i].AsSpan(4)));
            total += BinaryPrimitives.ReadUInt16BigEndian(packets[i].AsSpan(6));
        }
        Assert.Equal(200, total);
    }
}
