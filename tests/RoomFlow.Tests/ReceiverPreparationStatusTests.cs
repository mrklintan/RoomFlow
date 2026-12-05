using System.Collections.Immutable;
using System.Text.Json;
using RoomFlow.AirPlay.Discovery;
using RoomFlow.AirPlay.Runtime;
using RoomFlow.Application;
using RoomFlow.Core;
namespace RoomFlow.Tests;

public sealed class ReceiverPreparationStatusTests
{
    private const string Group="11111111-2222-3333-4444-555555555555";
    private static ServiceAdvertisement Ad(int member,int adapter,string flags="0x4")=>new("_airplay._tcp.local.",$"Synthetic {member}._airplay._tcp.local.",$"synthetic-{member}.local.",adapter,7000,[$"192.0.2.{member}"],
        ImmutableDictionary<string,string>.Empty.Add("deviceid",$"02:00:00:00:00:{member:00}").Add("model","AudioAccessory6,1").Add("features","0x0,0x10300").Add("tsid",Group).Add("gpn","Synthetic pair").Add("flags",flags),DateTimeOffset.UnixEpoch,DateTimeOffset.MaxValue);
    private static ServiceAdvertisement[] Idle()=>[Ad(1,1),Ad(1,2),Ad(2,1),Ad(2,2)];
    private static ReceiverId Observe(ReceiverRegistry registry,IEnumerable<ServiceAdvertisement> ads)
    {
        var physical=ReceiverProjection.Build(ads);var logical=ReceiverProjection.Logical(physical);registry.ObserveSnapshot(logical,physical);
        return Assert.Single(logical.Where(row=>row.Grouping==ReceiverGrouping.AdvertisedPair)).Id;
    }

    [Fact]
    public async Task ActualTwoMemberPrepareReplySurvivesActivityOnlyAdapterRefreshWithoutDiscardingRawStatus()
    {
        var registry=new ReceiverRegistry();var pair=Observe(registry,Idle());IReceiverCatalog catalog=registry;
        var expected=catalog.ResolveSelection([pair]);
        var(app,native)=GuardianControlTests.MemoryPipe.Pair();var connection=new NativeHostConnection(app,app);
        var host=new NativeAudioHost(registry,new NoCredentials(),connection,()=>{native.Dispose();return Task.CompletedTask;});
        Task producer=Task.Run(async()=>
        {
            await HostFrame.WriteAsync(native,3,"{\"protocol\":1,\"pcmRate\":44100,\"channels\":2,\"bits\":16,\"codec\":\"mf-aac\",\"runtimeQualified\":false}"u8.ToArray(),default);
            using(var command=JsonDocument.Parse((await HostFrame.ReadAsync(native,default).WaitAsync(TimeSpan.FromSeconds(3))).Bytes))
            {
                Assert.Equal(2,command.RootElement.GetProperty("command").GetProperty("groups")[0].GetProperty("members").GetArrayLength());
                Observe(registry,[Ad(1,1,"0x20004"),Ad(1,2),Ad(2,1,"0x20004"),Ad(2,2)]);
                await HostFrame.WriteAsync(native,0,JsonSerializer.SerializeToUtf8Bytes(new{id=1,ok=true,error=(string?)null}),default);
            }
            _=await HostFrame.ReadAsync(native,default).WaitAsync(TimeSpan.FromSeconds(3));
            await HostFrame.WriteAsync(native,0,JsonSerializer.SerializeToUtf8Bytes(new{id=2,ok=true,error=(string?)null}),default);
        });
        await host.PrepareGroupAsync(new([new(pair,new(100,25))]),AudioSessionPipeline.StreamFormat,default).WaitAsync(TimeSpan.FromSeconds(3));
        catalog.EnsureCurrentSelection(expected,PreparationCheckpoint.AfterReceiverPrepare);
        Assert.Equal(2,registry.Resolve(pair).Members.Length);
        foreach(var member in registry.Resolve(pair).Members)
        {
            Assert.False(member.ConflictingIdentity);Assert.True(member.AdvertisedCapabilities.ContainsKey("flags"));
            Assert.Equal(ReceiverAuthorizationMode.EncryptedSession,ReceiverAuthenticationPolicy.Select(member).Mode);
            Assert.Equal(0x20004u,ReceiverAuthenticationPolicy.Select(member).StatusFlags);
            Assert.Contains(member.Services,service=>service.Txt["flags"]=="0x4");Assert.Contains(member.Services,service=>service.Txt["flags"]=="0x20004");
        }
        await host.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(3));await producer.WaitAsync(TimeSpan.FromSeconds(3));
    }

    [Fact]
    public void OnlySessionActivityAndRelayAvailabilityMayChangeDuringPreparation()
    {
        for(int bit=0;bit<32;bit++)
        {
            var registry=new ReceiverRegistry();var pair=Observe(registry,Idle());IReceiverCatalog catalog=registry;var expected=catalog.ResolveSelection([pair]);
            string changed="0x"+(4u^(1u<<bit)).ToString("X");Observe(registry,[Ad(1,1,changed),Ad(1,2,changed),Ad(2,1),Ad(2,2)]);
            if(bit is 11 or 17)catalog.EnsureCurrentSelection(expected,PreparationCheckpoint.AfterReceiverPrepare);
            else Assert.Throws<RoomFlowException>(()=>catalog.EnsureCurrentSelection(expected,PreparationCheckpoint.AfterReceiverPrepare));
        }
    }

    [Fact]
    public void RelayAvailabilityRefreshOnSecondPairMemberPreservesPreparedTarget()
    {
        var registry = new ReceiverRegistry();
        ServiceAdvertisement[] Advertisements(string flags)
        {
            var airplay = Ad(2, 1, flags);
            var raop = airplay with { ServiceType = "_raop._tcp.local.", Txt = airplay.Txt.Remove("flags").Add("sf", flags) };
            return [Ad(1, 1), airplay, raop];
        }
        var pair = Observe(registry, Advertisements("0xB8C04"));
        IReceiverCatalog catalog = registry;
        var prepared = catalog.ResolveSelection([pair]);
        Observe(registry, Advertisements("0xB8404"));
        catalog.EnsureCurrentSelection(prepared, PreparationCheckpoint.AfterReceiverPrepare);
    }

    [Theory]
    [InlineData("pw","true")][InlineData("acl","1")][InlineData("act","2")]
    [InlineData("features","0x0,0x10000")][InlineData("features","bad")][InlineData("flags","invalid")]
    public void RealRestrictionCapabilityAndInvalidChangesRemainFailClosed(string key,string value)
    {
        var registry=new ReceiverRegistry();var pair=Observe(registry,Idle());IReceiverCatalog catalog=registry;var expected=catalog.ResolveSelection([pair]);
        var changed=Idle().Select(ad=>ad with{Txt=ad.Txt.SetItem(key,value)}).ToArray();Observe(registry,changed);
        Assert.Throws<RoomFlowException>(()=>catalog.EnsureCurrentSelection(expected,PreparationCheckpoint.AfterReceiverPrepare));
        if(key!="features")Assert.All(registry.Resolve(pair).Members,member=>Assert.Equal(ReceiverAuthorizationMode.Blocked,ReceiverAuthenticationPolicy.Select(member).Mode));
    }

    [Fact]
    public void SfAliasAgreementIgnoresOnlyActivityAndRestrictionConflictsAcrossAdaptersRemainBlocked()
    {
        var a=Ad(1,1) with{Txt=Ad(1,1).Txt.Add("sf","0x20004")};
        var same=Assert.Single(ReceiverProjection.Build([a,a with{InterfaceIndex=2,Txt=a.Txt.SetItem("sf","0x4")} ]));
        Assert.False(same.ConflictingIdentity);Assert.Equal(ReceiverAuthorizationMode.EncryptedSession,ReceiverAuthenticationPolicy.Select(same).Mode);
        foreach(string restriction in new[]{"0x2000C","0x20084","0x20204","invalid"})
        {
            var restricted=a with{InterfaceIndex=2,Txt=a.Txt.SetItem("sf",restriction)};
            var conflict=Assert.Single(ReceiverProjection.Build([a,restricted]));Assert.True(conflict.ConflictingIdentity);
            Assert.Equal(ReceiverAuthorizationMode.Blocked,ReceiverAuthenticationPolicy.Select(conflict).Mode);
        }
        var missing=Ad(1,1) with{Txt=Ad(1,1).Txt.Remove("flags")};
        var before=new ResolvedReceiver(new(new("single"),"Synthetic",[same.Id],false,GroupEvidence.Unknown),[same]);
        var after=before with{Members=[Assert.Single(ReceiverProjection.Build([missing]))]};
        Assert.NotEqual(ReceiverTargetChange.None,ReceiverTargetSnapshot.Change(before,after));
    }

    private sealed class NoCredentials:ICredentialStore
    {
        public Task<byte[]?> LoadAsync(ReceiverId receiver,CancellationToken token)=>Task.FromResult<byte[]?>(null);
        public Task SaveAsync(ReceiverId receiver,ReadOnlyMemory<byte> value,CancellationToken token)=>throw new InvalidOperationException();
        public Task DeleteAsync(ReceiverId receiver,CancellationToken token)=>throw new InvalidOperationException();
    }
}
