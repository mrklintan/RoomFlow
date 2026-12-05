using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Text;
using RoomFlow.AirPlay.Discovery;
using RoomFlow.Core;

namespace RoomFlow.Tests;

// Synthetic, locally generated wire fixtures. These are not HomePod or LAN evidence.
public sealed class DiscoveryTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
    private static DnsName Name(string value) => DnsName.ParseConstant(value);
    private static readonly DnsName Instance = Name("Test._airplay._tcp.local.");
    private static readonly DnsName Host = Name("test.local.");
    private static ImmutableDictionary<string, string> Txt(params (string Key, string Value)[] values) =>
        values.ToImmutableDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase);
    private static byte[] WireName(string value)
    {
        using var stream = new MemoryStream();
        foreach (string label in value.TrimEnd('.').Split('.'))
        {
            byte[] bytes = Encoding.UTF8.GetBytes(label);
            stream.WriteByte((byte)bytes.Length); stream.Write(bytes);
        }
        stream.WriteByte(0); return stream.ToArray();
    }
    private static byte[] Packet(params (string Name, ushort Type, uint Ttl, byte[] Data)[] records)
    {
        using var stream = new MemoryStream();
        byte[] header = new byte[12]; header[2] = 0x84;
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(6), (ushort)records.Length); stream.Write(header);
        foreach (var r in records)
        {
            stream.Write(WireName(r.Name)); byte[] rr = new byte[10];
            BinaryPrimitives.WriteUInt16BigEndian(rr, r.Type); rr[2] = 0x80; rr[3] = 1;
            BinaryPrimitives.WriteUInt32BigEndian(rr.AsSpan(4), r.Ttl);
            BinaryPrimitives.WriteUInt16BigEndian(rr.AsSpan(8), (ushort)r.Data.Length);
            stream.Write(rr); stream.Write(r.Data);
        }
        return stream.ToArray();
    }
    private static byte[] TxtWire(params string[] values) => values.SelectMany(v =>
    { var bytes = Encoding.UTF8.GetBytes(v); return new[] { (byte)bytes.Length }.Concat(bytes); }).ToArray();
    private static ImmutableArray<DnsRecord> Bundle(uint ttl = 120) =>
    [
        new(DnsProtocol.AirPlay, DnsType.Ptr, ttl, false, Instance.Key, Target: Instance),
        new(Instance, DnsType.Srv, ttl, true, "srv", Target: Host, Port: 7000),
        new(Instance, DnsType.Txt, ttl, true, "txt", Text: Txt(("deviceid", "02:00:00:00:00:01"))),
        new(Host, DnsType.A, ttl, true, "a", Address: IPAddress.Parse("192.0.2.1"))
    ];
    private static ServiceAdvertisement Service(string mac, string name = "Test", string type = "_airplay._tcp.local.", string? tsid = null,
        int adapter = 1, string model = "AudioAccessory5,1") =>
        new(type, name + "." + type, "test.local.", adapter, 7000, ["192.0.2.1"],
            tsid is null ? Txt(("deviceid", mac), ("model", model)) : Txt(("deviceid", mac), ("model", model), ("tsid", tsid)), Now, Now.AddMinutes(2));

    [Fact]
    public void DISC01_ParsesSrvPortTxtAndAddressesFromWire()
    {
        byte[] srv = [0, 0, 0, 0, 0x1b, 0x58, .. WireName("test.local.")];
        var packet = Packet(("_airplay._tcp.local.", 12, 120, WireName(Instance.Value)),
            (Instance.Value, 33, 120, srv), (Instance.Value, 16, 120, TxtWire("deviceid=02:00:00:00:00:01", "Model=first", "model=ignored")),
            (Host.Value, 1, 120, [192, 0, 2, 1]), (Host.Value, 28, 120, IPAddress.Parse("fe80::123").GetAddressBytes()));
        Assert.True(DnsProtocol.TryRead(packet, out var records));
        var cache = new DiscoveryCache(); cache.Apply(7, records, Now);
        var service = Assert.Single(cache.Advertisements(Now));
        Assert.Equal((ushort)7000, service.Port); Assert.Equal("first", service.Txt["MODEL"]);
        Assert.Contains("fe80::123%7", service.Addresses);
        Assert.Equal(2, service.Addresses.Length);
    }

    [Fact]
    public void DISC01_CompressionCanReferenceEarlierName()
    {
        var packet = Packet(("_airplay._tcp.local.", 12, 120, [4, 84, 101, 115, 116, 0xc0, 12]));
        Assert.True(DnsProtocol.TryRead(packet, out var records));
        Assert.Equal(Instance.Key, Assert.Single(records).Target!.Key);
    }

    [Fact]
    public void DISC01_TruncationAndMalformedLengthsNeverProducePartialOutput()
    {
        var packet = Packet((Instance.Value, 16, 120, TxtWire("deviceid=02:00:00:00:00:01")));
        for (int length = 0; length < packet.Length; length++)
        { Assert.False(DnsProtocol.TryRead(packet.AsSpan(0, length), out var records)); Assert.Empty(records); }
        Assert.False(DnsProtocol.TryRead(Packet((Instance.Value, 16, 120, [8, 65])), out _));
        Assert.False(DnsProtocol.TryRead(Packet((Host.Value, 1, 120, [1, 2, 3])), out _));
        Assert.False(DnsProtocol.TryRead(Packet((Instance.Value, 12, 120, [0xc0, 255])), out _));
        Assert.False(DnsProtocol.TryRead(new byte[9001], out _));
        packet[2] |= 2; Assert.False(DnsProtocol.TryRead(packet, out _));
    }

    [Fact]
    public void DISC01_UntrustedDatagramFuzzIsBoundedAndDoesNotThrow()
    {
        var random = new Random(2751);
        for (int i = 0; i < 2000; i++)
        { byte[] data = new byte[random.Next(12, 2000)]; random.NextBytes(data); data[2] = 0x84; data[3] = 0; DnsProtocol.TryRead(data, out _); }
    }

    [Fact]
    public void DISC01_ExpiryGoodbyeAndCacheFlushRespectGrace()
    {
        var cache = new DiscoveryCache(); cache.Apply(1, Bundle(), Now);
        cache.Apply(1, [Bundle()[0] with { Ttl = 0 }], Now.AddSeconds(5));
        Assert.Single(cache.Advertisements(Now.AddSeconds(5.5)));
        Assert.Empty(cache.Advertisements(Now.AddSeconds(6)));
        cache = new(); cache.Apply(1, Bundle(2), Now);
        Assert.Empty(cache.Advertisements(Now.AddSeconds(2)));
        cache = new(); cache.Apply(1, Bundle(), Now);
        cache.Apply(1, [Bundle()[3] with { DataKey = "b", Address = IPAddress.Parse("192.0.2.2") }], Now.AddSeconds(2));
        Assert.Equal(2, Assert.Single(cache.Advertisements(Now.AddSeconds(2.5))).Addresses.Length);
        Assert.Equal("192.0.2.2", Assert.Single(Assert.Single(cache.Advertisements(Now.AddSeconds(3))).Addresses));
    }

    [Fact]
    public void DISC01_SiblingRecordsAndNetworkInterfacesAreIndependent()
    {
        var cache = new DiscoveryCache(); cache.Apply(1, Bundle(), Now);
        cache.Apply(1, [Bundle()[3] with { DataKey = "b", Address = IPAddress.Parse("192.0.2.2") }], Now.AddMilliseconds(500));
        Assert.Equal(2, Assert.Single(cache.Advertisements(Now.AddSeconds(2))).Addresses.Length);
        cache.Apply(2, Bundle(), Now);
        cache.RetainInterfaces([2]);
        Assert.Equal(2, Assert.Single(cache.Advertisements(Now)).InterfaceIndex);
        cache.RetainInterfaces([]); Assert.Empty(cache.Advertisements(Now));
    }

    [Fact]
    public void DISC01_IncompleteServicesDoNotMasqueradeAsAvailable()
    {
        var cache = new DiscoveryCache(); cache.Apply(1, Bundle().RemoveAt(3), Now);
        Assert.Empty(cache.Advertisements(Now));
        Assert.Contains(cache.Questions(Now), q => q.Type == DnsType.A);
        cache.Apply(2, [Bundle()[3]], Now); Assert.Empty(cache.Advertisements(Now));
        cache.Apply(1, [Bundle()[3]], Now); Assert.Single(cache.Advertisements(Now));
    }

    [Fact]
    public void DISC01_CacheNeverExceedsCapacity()
    {
        var cache = new DiscoveryCache();
        for (int i = 0; i < 2200; i++) cache.Apply(1, [new(Host, DnsType.A, 120, false, i.ToString(), Address: IPAddress.Loopback)], Now);
        Assert.Equal(DiscoveryCache.MaximumCachedRecords, cache.Count); Assert.True(cache.CapacityDrops > 0);
    }

    [Fact]
    public void DISC02_DeduplicatesAirplayRaopAndAdaptersWithoutNameIdentity()
    {
        var airplay = Service("02:00:00:00:00:01");
        var raop = Service("", "020000000001@Test", "_raop._tcp.local.") with { Txt = Txt(("am", "AudioAccessory5,1")) };
        var devices = ReceiverProjection.Build([airplay, raop, airplay with { InterfaceIndex = 2 }, Service("02:00:00:00:00:02")]);
        Assert.Equal(2, devices.Length);
        Assert.Equal(3, devices[0].Services.Length);
        Assert.Equal(ReceiverIdentityEvidence.AdvertisedDeviceId, devices[0].IdentityEvidence);
        Assert.Equal(devices[0].DisplayName, devices[1].DisplayName);
    }

    [Fact]
    public void DISC02_UnresolvedAndConflictingIdentityAreExplicit()
    {
        var unknown = Assert.Single(ReceiverProjection.Build([Service("")]));
        Assert.Equal(ReceiverIdentityEvidence.UnresolvedService, unknown.IdentityEvidence);
        var conflict = Assert.Single(ReceiverProjection.Build([Service("02:00:00:00:00:01", "020000000002@Test", "_raop._tcp.local.")]));
        Assert.True(conflict.ConflictingIdentity);
        Assert.Equal(ReceiverGrouping.ConflictingGroup, Assert.Single(ReceiverProjection.Logical([conflict])).Grouping);
    }

    [Theory]
    [InlineData(1, ReceiverGrouping.IncompletePair)]
    [InlineData(2, ReceiverGrouping.AdvertisedPair)]
    [InlineData(3, ReceiverGrouping.ConflictingGroup)]
    public void GROUP01_TsidReportsEvidenceWithoutClaimingAudio(int count, ReceiverGrouping grouping)
    {
        const string group = "11111111-2222-3333-4444-555555555555";
        var devices = ReceiverProjection.Build(Enumerable.Range(1, count).Select(i => Service($"02:00:00:00:00:{i:00}", tsid: group)));
        var all = ReceiverProjection.Logical(devices);
        var logical = Assert.Single(all.Where(row => row.Id.Value.StartsWith("stereo-advertisement:", StringComparison.Ordinal)));
        Assert.Equal(count, all.Count(row => row.Grouping == ReceiverGrouping.Single));
        Assert.All(all.Where(row => row.Grouping == ReceiverGrouping.Single), row => Assert.True(row.IsIndividualAlternative));
        Assert.Equal(grouping, logical.Grouping); Assert.False(logical.StereoConfirmed);
        Assert.Equal(count, logical.Members.Length);
    }

    [Fact]
    public void AdvertisedPairUsesSharedGroupNameWithoutChangingIdentityOrInventingLeaderChannels()
    {
        const string group="11111111-2222-3333-4444-555555555555";
        var a=Service("02:00:00:00:00:01",tsid:group);var b=Service("02:00:00:00:00:02",tsid:group);
        a=a with{Txt=a.Txt.Add("gpn","Högtalare Par").Add("igl","1")};b=b with{Txt=b.Txt.Add("gpn","Högtalare Par").Add("igl","0")};
        LogicalReceiver Pair(params ServiceAdvertisement[] services)=>Assert.Single(ReceiverProjection.Logical(ReceiverProjection.Build(services)).Where(row=>row.Grouping==ReceiverGrouping.AdvertisedPair));
        var pair=Pair(a,b);Assert.Equal("Högtalare Par",pair.DisplayName);Assert.False(pair.StereoConfirmed);Assert.Equal(2,pair.Members.Length);
        Assert.Equal(pair.Id,Pair(b,a).Id);Assert.Equal(pair.Id,Pair(a,b with{Txt=b.Txt.SetItem("gpn","Other")}).Id);
        Assert.NotEqual("Högtalare Par",Pair(a,b with{Txt=b.Txt.SetItem("gpn","Other")}).DisplayName);
        Assert.NotEqual("Högtalare Par",Pair(a,b with{Txt=b.Txt.Remove("gpn")}).DisplayName);
        var safe=Pair(a with{Txt=a.Txt.SetItem("gpn","Pair\r\nName")},b with{Txt=b.Txt.SetItem("gpn","Pair\r\nName")});Assert.Equal("Pair  Name",safe.DisplayName);
    }

    [Fact]
    public void GROUP01_NameGidAndNonHomePodTsidDoNotCreateAPair()
    {
        var devices = ReceiverProjection.Build([Service("02:00:00:00:00:01"), Service("02:00:00:00:00:02")]);
        Assert.Equal(2, ReceiverProjection.Logical(devices).Length);
        var tvs = ReceiverProjection.Build([Service("02:00:00:00:00:01", tsid: Guid.Empty.ToString(), model: "AppleTV14,1"),
            Service("02:00:00:00:00:02", tsid: Guid.Empty.ToString(), model: "AppleTV14,1")]);
        Assert.Equal(2, ReceiverProjection.Logical(tvs).Length);
        var advertisedGroup = Service("02:00:00:00:00:01") with { Txt = Txt(("deviceid", "02:00:00:00:00:01"), ("gid", "same")) };
        Assert.Equal(ReceiverGrouping.Single, Assert.Single(ReceiverProjection.Logical(ReceiverProjection.Build([advertisedGroup]))).Grouping);
    }

    [Fact]public void MissingDefaultSecurityFieldCannotHideARestrictiveConflictingAdvertisement()
    {
        var first=Service("02:00:00:00:00:01") with{Txt=Txt(("deviceid","02:00:00:00:00:01"),("model","AudioAccessory5,1"),("features","0x0,0x10000"))};
        var descriptor=Assert.Single(ReceiverProjection.Build([first,first with{InterfaceIndex=2,Txt=first.Txt.Add("pw","true")} ]));
        Assert.True(descriptor.ConflictingIdentity);Assert.Equal(ReceiverGrouping.ConflictingGroup,Assert.Single(ReceiverProjection.Logical([descriptor])).Grouping);
    }

    [Fact]public void AuthoritativeAirPlaySpeakerModelCannotBeErasedByRaopMetadata()
    {
        var airplay=Service("02:00:00:00:00:01",tsid:"11111111-2222-3333-4444-555555555555");
        var raop=Service("02:00:00:00:00:01","020000000001@Test","_raop._tcp.local.",model:"OtherModel");
        var receiver=Assert.Single(ReceiverProjection.Build([airplay,raop]));Assert.Equal(ReceiverKind.Speaker,receiver.Kind);Assert.Equal("AudioAccessory5,1",receiver.Capabilities?.Model);Assert.False(receiver.ConflictingIdentity);
        Assert.Contains(ReceiverProjection.Logical([receiver]),row=>row.IsIndividualAlternative&&row.Grouping==ReceiverGrouping.Single);
    }

    [Fact]
    public void IndividualAlternativesSurviveGroupMetadataConflictButNotIdentityEndpointOrSecurityConflict()
    {
        var first=Service("02:00:00:00:00:01",tsid:"11111111-2222-3333-4444-555555555555");
        var changedGroup=first with{InterfaceIndex=2,Txt=first.Txt.SetItem("tsid","aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee")};
        var descriptor=Assert.Single(ReceiverProjection.Build([first,changedGroup]));Assert.False(descriptor.ConflictingIdentity);Assert.True(descriptor.ConflictingGroupMembership);
        var individual=Assert.Single(ReceiverProjection.Logical([descriptor]));Assert.Equal(descriptor.Id,individual.Id);Assert.Equal(ReceiverGrouping.Single,individual.Grouping);Assert.True(individual.IsIndividualAlternative);
        foreach(var conflict in new[]{first with{Port=7001},first with{Host="other.local."},first with{Txt=first.Txt.SetItem("pw","true")}})
        {
            var input=first with{Txt=first.Txt.SetItem("pw","false")};
            var unsafeDevice=Assert.Single(ReceiverProjection.Build([input,conflict with{InterfaceIndex=2}]));
            Assert.True(unsafeDevice.ConflictingIdentity);Assert.Equal(ReceiverGrouping.ConflictingGroup,Assert.Single(ReceiverProjection.Logical([unsafeDevice])).Grouping);
        }
    }

    [Theory]
    [InlineData("0x1,0x300", 0x30000000001UL)]
    [InlineData("FFFFFFFF,FFFFFFFF", ulong.MaxValue)]
    [InlineData("0x0x1", null)]
    [InlineData("100000000", null)]
    [InlineData("1,2,3", null)]
    public void DISC01_FeatureWordsUseLowThenHighOrder(string value, ulong? expected) => Assert.Equal(expected, ReceiverProjection.ParseFeatures(value));

    [Fact]
    public void SEC01_ExportContainsNoPrivateValuesOrUnknownKeys()
    {
        var input = Service("02:00:00:00:00:01", "PRIVATE-NAME", tsid: "11111111-2222-3333-4444-555555555555") with
        { Host = "PRIVATE-HOST.local.", Txt = Service("02:00:00:00:00:01").Txt.Add("PRIVATE-KEY", "PRIVATE-VALUE").Add("gpn", "PRIVATE-GROUP-NAME") };
        string json = DiscoveryReport.Sanitize(ReceiverProjection.Build([input]), new(1, 10, 0, 0, 0, 0, 4));
        foreach (string secret in new[] { "PRIVATE", "02:00:00:00:00:01", "020000000001", "192.0.2.1", "AudioAccessory5,1", "11111111-2222" })
            Assert.DoesNotContain(secret, json);
        Assert.Contains("receiver-", json);
    }

    [Fact]
    public void SEC01_RawDestinationRejectsGitAncestorsAndExistingFiles()
    {
        string root = Path.Combine(Path.GetTempPath(), "roomflow-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "repository", "sub"));
        File.WriteAllText(Path.Combine(root, "repository", ".git"), "gitdir: elsewhere");
        try
        {
            Assert.Throws<ArgumentException>(() => DiscoveryReport.ValidateRawDestination(Path.Combine(root, "repository", "sub", "raw.json")));
            string raw = Path.Combine(root, "raw.json");
            Assert.Equal(raw, DiscoveryReport.ValidateRawDestination(raw));
            File.WriteAllText(raw, "existing");
            Assert.Throws<ArgumentException>(() => DiscoveryReport.ValidateRawDestination(raw));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task LIFE03_DiscoveryCancellationDisposesTransportWithoutSession()
    {
        var fake = new FakeTransport();
        var discovery = new MdnsReceiverDiscovery(() => fake);
        using var cancel = new CancellationTokenSource();
        var run = Task.Run(async () => { await foreach (var ignored in discovery.WatchAsync(cancel.Token)) { } });
        await fake.Queried.Task.WaitAsync(TimeSpan.FromSeconds(3)); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.True(fake.Disposed);
    }
    private sealed class FakeTransport : IMdnsTransport
    {
        public TaskCompletionSource Queried { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Disposed { get; private set; }
        public TransportStatus Status => new(1, 0, 0, 0) { ActiveInterfaces = [1] };
        public IEnumerable<DiscoveryDatagram> Drain(int maximum) => [];
        public void RefreshInterfaces(CancellationToken cancellationToken) { }
        public Task QueryAsync(DnsQueryBatch batch, CancellationToken cancellationToken) { Queried.TrySetResult(); return Task.CompletedTask; }
        public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
    }
}
