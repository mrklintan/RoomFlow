using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using RoomFlow.AirPlay.Discovery;
using RoomFlow.AirPlay.Runtime;
using RoomFlow.Application;
using RoomFlow.Core;
namespace RoomFlow.Tests;

public sealed class TargetComparisonDiagnosticsTests
{
    private static ServiceAdvertisement Ad(int member,int adapter=1,bool raop=false)=>new(raop?"_raop._tcp.local.":"_airplay._tcp.local.","PRIVATE-NAME",$"PRIVATE-HOST-{member}.local.",adapter,7000,[$"192.0.2.{member}"],ImmutableDictionary<string,string>.Empty.Add("deviceid",$"02:00:00:00:00:{member:00}").Add("model","AudioAccessory6,1").Add("features","0x0,0x10300").Add("flags","0x4").Add("tsid","11111111-2222-3333-4444-555555555555"),DateTimeOffset.UnixEpoch,DateTimeOffset.MaxValue);
    private static ReceiverId Observe(ReceiverRegistry registry,IEnumerable<ServiceAdvertisement> ads)
    {
        var physical=ReceiverProjection.Build(ads);var logical=ReceiverProjection.Logical(physical);registry.ObserveSnapshot(logical,physical);return Assert.Single(logical.Where(row=>row.Grouping==ReceiverGrouping.AdvertisedPair)).Id;
    }
    [Fact]
    public async Task ActualTwoMemberGuardExceptionAndWrappersPreserveAggregateDropAndRawServiceDeltaThroughStopExport()
    {
        var registry=new ReceiverRegistry();var pair=Observe(registry,[Ad(1),Ad(1,raop:true),Ad(2),Ad(2,raop:true)]);
        var(app,native)=GuardianControlTests.MemoryPipe.Pair();var connection=new NativeHostConnection(app,app);
        var host=new NativeAudioHost(registry,new NoCredentials(),connection,()=>{native.Dispose();return Task.CompletedTask;});
        var next=new TestSessionPipeline{HoldPrepare=true};var coordinator=new SessionCoordinator(new Factory(new AudioSessionPipeline(host,host,new Routing()),next));
        Task producer=Task.Run(async()=>
        {
            await HostFrame.WriteAsync(native,3,"{\"protocol\":1,\"pcmRate\":44100,\"channels\":2,\"bits\":16,\"codec\":\"mf-aac\",\"runtimeQualified\":false}"u8.ToArray(),default);
            _=await HostFrame.ReadAsync(native,default).WaitAsync(TimeSpan.FromSeconds(3));
            Observe(registry,[Ad(1),Ad(1,raop:true),Ad(2) with{Txt=Ad(2).Txt.SetItem("flags","0x100004")},Ad(2,raop:true)]);
            await HostFrame.WriteAsync(native,0,JsonSerializer.SerializeToUtf8Bytes(new{id=1,ok=true,error=(string?)null}),default);
            _=await HostFrame.ReadAsync(native,default).WaitAsync(TimeSpan.FromSeconds(3));
            await HostFrame.WriteAsync(native,0,JsonSerializer.SerializeToUtf8Bytes(new{id=2,ok=true,error=(string?)null}),default);
        });
        Assert.Equal(SessionStartResult.Failed,await coordinator.StartAsync(new([new(pair,new(100,25))])).WaitAsync(TimeSpan.FromSeconds(4)));await producer;
        var failure=Assert.Single(coordinator.Snapshot.Errors);Assert.Equal(PreparationCheckpoint.AfterReceiverPrepare,failure.PreparationCheckpoint);
        Assert.Equal(ReceiverTargetChange.AuthenticationAdvertisement,failure.TargetChange);Assert.Equal(2,failure.Preparation!.SessionAuthorizationMembers);
        var comparison=failure.Preparation.TargetComparison!;Assert.Equal(2,comparison.TotalChanges);
        var aggregate=Assert.Single(comparison.Changes.Where(change=>change.Scope==ReceiverAdvertisementScope.Aggregate));
        Assert.Equal(2,aggregate.MemberOrdinal);Assert.Equal(ReceiverPropertyValueClass.UnsignedNumber,aggregate.BeforeClass);Assert.Equal(ReceiverPropertyValueClass.Missing,aggregate.AfterClass);Assert.Equal(4u,aggregate.BeforeStatus);Assert.Null(aggregate.AfterStatus);
        var service=Assert.Single(comparison.Changes.Where(change=>change.Scope==ReceiverAdvertisementScope.AirPlayService));
        Assert.Equal(2,service.MemberOrdinal);Assert.Equal(4u,service.BeforeStatus);Assert.Equal(0x100004u,service.AfterStatus);Assert.Equal(0x100000u,service.StatusXor);
        await coordinator.StopAsync();Assert.Equal(SessionPhase.Ready,coordinator.Snapshot.Phase);Assert.Empty(coordinator.Snapshot.Errors);Assert.False(coordinator.Snapshot.RoutingOwned);
        using(var json=await Export(coordinator.Snapshot))
        {
            var detail=json.RootElement.GetProperty("preparationFailure").GetProperty("details").GetProperty("targetComparison");Assert.Equal(2,detail.GetProperty("totalChanges").GetInt32());Assert.False(detail.GetProperty("truncated").GetBoolean());
            Assert.Contains(detail.GetProperty("changes").EnumerateArray(),item=>item.GetProperty("comparisonStatusXor").ValueKind==JsonValueKind.Number&&item.GetProperty("comparisonStatusXor").GetUInt32()==0x100000u);
            string text=json.RootElement.GetRawText();foreach(string secret in new[]{"PRIVATE","192.0.2","02:00","11111111"})Assert.DoesNotContain(secret,text);
        }
        var again=coordinator.StartAsync(new([new(new("OTHER-TARGET"),new(100,25))]));Assert.Null(coordinator.Snapshot.LastAttemptFailure);
        using(var json=await Export(coordinator.Snapshot))Assert.Equal(JsonValueKind.Null,json.RootElement.GetProperty("preparationFailure").ValueKind);
        await coordinator.StopAsync();Assert.Equal(SessionStartResult.Cancelled,await again);await coordinator.CloseAsync();
    }

    [Fact]
    public async Task ComparisonRecordsOnlyActualGuardDifferencesAndBoundsAllChangedFields()
    {
        var registry=new ReceiverRegistry();var pair=Observe(registry,[Ad(1),Ad(2)]);IReceiverCatalog catalog=registry;var before=catalog.ResolveSelection([pair]);
        Observe(registry,[Ad(1) with{Txt=Ad(1).Txt.SetItem("flags","0x20004")},Ad(2)]);
        catalog.EnsureCurrentSelection(before);Assert.Empty(ReceiverTargetComparison.Capture(before,catalog.ResolveSelection([pair])).Changes);
        Observe(registry,[Ad(1) with{Txt=Ad(1).Txt.SetItem("features","0,10300")},Ad(2)]);
        var error=Assert.Throws<RoomFlowException>(()=>catalog.EnsureCurrentSelection(before));var representation=error.TargetComparison!;
        Assert.All(representation.Changes,change=>{Assert.Equal(ReceiverTargetProperty.Features,change.Property);Assert.True(change.RepresentationOnly);Assert.Equal(0ul,change.FeatureXor);});
        var oldAds=Enumerable.Range(1,20).Select(adapter=>Ad(1,adapter)).Append(Ad(2)).ToArray();Observe(registry,oldAds);before=catalog.ResolveSelection([pair]);
        Observe(registry,oldAds.Select(ad=>ad.Host=="PRIVATE-HOST-1.local."?ad with{Txt=ad.Txt.SetItem("features","0x2,0x10300").SetItem("flags","0x100004")}:ad));
        error=Assert.Throws<RoomFlowException>(()=>catalog.EnsureCurrentSelection(before));Assert.Equal(42,error.TargetComparison!.TotalChanges);Assert.Equal(32,error.TargetComparison.Changes.Length);
        var wrapped=PreparationFailures.Wrap(error,PreparationStage.ReceiverPrepare);
        var snapshot=new SessionSnapshot(SessionPhase.Ready,[pair],[],[],false,0,false){LastAttemptFailure=new(wrapped.Code,wrapped.Message,wrapped.PreparationCheckpoint,wrapped.TargetChange,wrapped.Preparation)};
        using var json=await Export(snapshot);var observation=json.RootElement.GetProperty("preparationFailure").GetProperty("details").GetProperty("targetComparison");Assert.True(observation.GetProperty("truncated").GetBoolean());Assert.Equal(32,observation.GetProperty("changes").GetArrayLength());
    }
    [Theory]
    [InlineData("pw","false","False",true)][InlineData("pw","false","true",false)]
    [InlineData("acl","0","00",true)][InlineData("acl","0","1",false)]
    [InlineData("act","0","00",true)][InlineData("act","0","2",false)]
    [InlineData("pw",null,"false",true)][InlineData("acl",null,"00",true)][InlineData("act",null,"0",true)]
    public void PublicValueClassesDistinguishPolicyEquivalentSpellingFromRestrictionsWithoutRawValues(string key,string? previous,string current,bool equivalent)
    {
        var old=Ad(1);old=old with{Txt=previous is null?old.Txt.Remove(key):old.Txt.SetItem(key,previous)};
        var registry=new ReceiverRegistry();var pair=Observe(registry,[old,Ad(2)]);IReceiverCatalog catalog=registry;var before=catalog.ResolveSelection([pair]);
        Observe(registry,[old with{Txt=old.Txt.SetItem(key,current)},Ad(2)]);
        var error=Assert.Throws<RoomFlowException>(()=>catalog.EnsureCurrentSelection(before));
        Assert.NotEmpty(error.TargetComparison!.Changes);Assert.All(error.TargetComparison.Changes,change=>Assert.Equal(equivalent,change.RepresentationOnly));
    }
    private static async Task<JsonDocument> Export(SessionSnapshot snapshot){var diagnostics=new SanitizedDiagnostics();diagnostics.Update(snapshot,[]);using var stream=new MemoryStream();await diagnostics.ExportSanitizedAsync(stream,default);return JsonDocument.Parse(stream.ToArray());}
    private sealed class Factory(params ISessionPipeline[] pipelines):ISessionPipelineFactory{private int next;public ISessionPipeline Create()=>pipelines[next++];}
    private sealed class NoCredentials:ICredentialStore{public Task<byte[]?> LoadAsync(ReceiverId id,CancellationToken token)=>Task.FromResult<byte[]?>(null);public Task SaveAsync(ReceiverId id,ReadOnlyMemory<byte> value,CancellationToken token)=>throw new InvalidOperationException();public Task DeleteAsync(ReceiverId id,CancellationToken token)=>throw new InvalidOperationException();}
    private sealed class Routing:IAudioRouting{public Task<RoutingLease> PrepareAsync(CancellationToken token)=>Task.FromResult(new RoutingLease(Guid.NewGuid(),"synthetic"));public Task CommitAsync(RoutingLease lease,CancellationToken token)=>throw new InvalidOperationException();public Task RestoreAsync(RoutingLease lease,CancellationToken token)=>Task.CompletedTask;public Task RecoverAsync(CancellationToken token)=>throw new InvalidOperationException();}
}
