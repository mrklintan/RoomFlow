using System.Collections.Immutable;
using RoomFlow.App;
using RoomFlow.Application;
using RoomFlow.Core;
namespace RoomFlow.Tests;
public sealed class ReceiverRegistryTests
{
    private static readonly ReceiverId A=new("synthetic-a"), B=new("synthetic-b"), Pair=new("synthetic-pair");
    private static LogicalReceiver Single(ReceiverId id)=>new(id,id.Value,[id],false,GroupEvidence.Unknown){Grouping=ReceiverGrouping.Single,IsIndividualAlternative=true};
    private static LogicalReceiver Stereo(ReceiverId? id=null)=>new(id??Pair,"Synthetic pair",[A,B],false,GroupEvidence.ProtocolAdvertisement){Grouping=ReceiverGrouping.AdvertisedPair};
    private static ReceiverDescriptor Physical(ReceiverId id,int seconds=1)=>new(id,id.Value,[id==A?"192.0.2.1":"192.0.2.2"],ImmutableDictionary<string,ushort>.Empty.Add("_airplay._tcp.local.",7000),ReceiverKind.Speaker,ImmutableDictionary<string,string>.Empty,DateTimeOffset.UnixEpoch.AddSeconds(seconds)){IdentityEvidence=ReceiverIdentityEvidence.AdvertisedDeviceId};
    private static ReceiverRegistry Complete(){var registry=new ReceiverRegistry();registry.ObserveSnapshot([Single(A),Single(B),Stereo()],[Physical(A),Physical(B)]);return registry;}
    [Fact]public void CurrentPairAndPhysicalAlternativesAreSelectableButOverlappingStartsAreRejected()
    {
        var registry=Complete();Assert.True(registry.IsSelectable(A));Assert.True(registry.IsSelectable(B));Assert.True(registry.IsSelectable(Pair));
        Assert.NotEqual(ControlPreferences.Key(A),ControlPreferences.Key(Pair));
        IReceiverCatalog catalog=registry;Assert.Single(catalog.ResolveSelection([A]));Assert.Equal(2,catalog.ResolveSelection([A,B]).Length);Assert.Equal(2,catalog.ResolveSelection([Pair])[0].Members.Length);
        Assert.Throws<RoomFlowException>(()=>catalog.ResolveSelection([A,Pair]));Assert.Throws<RoomFlowException>(()=>catalog.ResolveSelection([A,A]));
    }
    [Fact]public void ExplicitChoiceClearsOnlyOverlappingAlternativesInBothDirections()
    {
        var registry=Complete();Assert.Equal([Pair],ReceiverSelectionPolicy.OverlappingSelections(registry,A,[Pair,A]).ToArray());
        Assert.Equal([A,B],ReceiverSelectionPolicy.OverlappingSelections(registry,Pair,[A,B,Pair]).ToArray());
        Assert.Empty(ReceiverSelectionPolicy.OverlappingSelections(registry,B,[A,B]));
    }
    [Fact]public void IncompleteObservationEnablesOnlyCurrentIndividualAndRetainsRunningSnapshot()
    {
        var registry=Complete();var running=registry.Resolve(Pair);
        registry.ObserveSnapshot([Single(A),Stereo() with{Grouping=ReceiverGrouping.IncompletePair,Members=[A]}],[Physical(A,2)]);
        Assert.True(registry.IsSelectable(A));Assert.False(registry.IsSelectable(B));Assert.False(registry.IsSelectable(Pair));
        Assert.Equal(2,running.Members.Length);
        Assert.False(ReceiverSelectionPolicy.Reconcile(registry,[new(Pair,true)],[Pair]).Single().Deselect);
        Assert.True(ReceiverSelectionPolicy.Reconcile(registry,[new(Pair,true)],[]).Single().Deselect);
    }
    [Fact]public void HistoricalConflictRowRefreshesIntoCurrentIndividualWithoutChangingStableControls()
    {
        var registry=new ReceiverRegistry();var blocked=Single(A) with{Grouping=ReceiverGrouping.ConflictingGroup};
        registry.ObserveSnapshot([blocked],[Physical(A) with{ConflictingIdentity=true}]);
        var row=new ReceiverRowViewModel(blocked,()=>{},_=>{},new(77,135),25);row.SetCatalogSelectable(registry.IsSelectable(A));Assert.False(row.CanSelect);
        var live=Single(A) with{DisplayName="Renamed individual"};registry.ObserveSnapshot([live],[Physical(A,2)]);row.Refresh(live);row.SetCatalogSelectable(registry.IsSelectable(A));row.Selected=true;
        Assert.True(row.CanSelect);Assert.True(row.Selected);Assert.Equal(77,row.IndividualVolume);Assert.Equal(135,row.DelayMilliseconds);Assert.Equal(A,row.Id);
    }
    [Fact]public void PreparationSnapshotIgnoresCosmeticRefreshButRejectsEndpointMembershipAndSecurityChange()
    {
        var registry=Complete();IReceiverCatalog catalog=registry;var snapshot=catalog.ResolveSelection([Pair]);
        registry.ObserveSnapshot([Single(A),Single(B),Stereo() with{DisplayName="New name"}],[Physical(A,20) with{DisplayName="Renamed"},Physical(B,20)]);catalog.EnsureCurrentSelection(snapshot);
        registry.ObserveSnapshot([Single(A),Single(B),Stereo()],[Physical(A,21) with{Addresses=["192.0.2.9"]},Physical(B,21)]);Assert.Throws<RoomFlowException>(()=>catalog.EnsureCurrentSelection(snapshot));
        registry.ObserveSnapshot([Single(A),Single(B),Stereo()],[Physical(A,22) with{AdvertisedCapabilities=ImmutableDictionary<string,string>.Empty.Add("sf","0x80")},Physical(B,22)]);Assert.Throws<RoomFlowException>(()=>catalog.EnsureCurrentSelection(snapshot));
        registry.ObserveSnapshot([Single(A)],[Physical(A,23)]);Assert.Throws<RoomFlowException>(()=>catalog.EnsureCurrentSelection(snapshot));
    }
    [Fact]public void ExplicitStartKeepsBothPhysicalEndpointsAcrossRemovalAndReplacement()
    {
        var registry = Complete();
        var request = new SessionRequest([new(Pair, new(100, 25))]);
        var running = request.CaptureTargets(registry);
        registry.ObserveSnapshot([], []);
        Assert.Throws<RoomFlowException>(() => request.CaptureTargets(registry));
        Assert.Equal(2, running.Targets!.Resolve(Pair).Members.Length);
        registry.ObserveSnapshot([Single(A), Single(B), Stereo()], [Physical(A), Physical(B) with { Addresses = ["192.0.2.90"] }]);
        Assert.Equal("192.0.2.2", running.Targets.Resolve(Pair).Members.Single(member => member.Id == B).Addresses.Single());
        Assert.Equal("192.0.2.90", request.CaptureTargets(registry).Targets!.Resolve(Pair).Members.Single(member => member.Id == B).Addresses.Single());
    }
    [Fact]public async Task StopThenStartDifferentRoomUsesFreshSelectionEvenIfDiscoveryClearsDuringStart()
    {
        var registry = Complete();
        var factory = new RecordingFactory();
        var coordinator = new SessionCoordinator(factory);
        async Task Start(ReceiverId id)
        {
            var attempt = new ExplicitSessionStart(registry, null, coordinator);
            Assert.Equal(SessionStartResult.Started, await attempt.RunAsync(new([new(id, new(100, 25))]), () => true,
                () => { registry.ObserveSnapshot([], []); return Task.CompletedTask; }, default));
            Assert.Equal(id, Assert.Single(coordinator.Snapshot.Selected));
            Assert.Equal(id, factory.Latest!.Targets!.Resolve(id).Logical.Id);
        }
        await Start(Pair);
        await coordinator.StopAsync();
        registry.ObserveSnapshot([Single(B)], [Physical(B) with { Addresses = ["192.0.2.99"] }]);
        await Start(B);
        Assert.Equal("192.0.2.99", factory.Latest!.Targets!.Resolve(B).Members.Single().Addresses.Single());
        Assert.Throws<RoomFlowException>(() => factory.Latest.Targets.Resolve(Pair));
        await coordinator.CloseAsync();
    }

    private sealed class RecordingFactory : ISessionPipelineFactory
    {
        public SessionRequest? Latest { get; private set; }
        public ISessionPipeline Create() => new TestSessionPipeline();
        public ISessionPipeline Create(SessionRequest request) { Latest = request; return Create(); }
    }

    [Fact]public void GroupAmbiguityDoesNotBlockIdentityButMissingEndpointOrIdentityConflictDoes()
    {
        var registry=new ReceiverRegistry();registry.ObserveSnapshot([Single(A),Single(B),Stereo()],[Physical(A) with{ConflictingGroupMembership=true},Physical(B)]);
        Assert.True(registry.IsSelectable(A));Assert.True(registry.IsSelectable(B));Assert.False(registry.IsSelectable(Pair));
        foreach(var invalid in new[]{Physical(A) with{ConflictingIdentity=true},Physical(A) with{IdentityEvidence=ReceiverIdentityEvidence.UnresolvedService},Physical(A) with{Addresses=[]},Physical(A) with{Ports=ImmutableDictionary<string,ushort>.Empty}})
        {registry.ObserveSnapshot([Single(A)],[invalid]);Assert.False(registry.IsSelectable(A));}
    }
    [Fact]public void NewObservationClearsStaleFutureSelectionWithoutInvalidatingRetainedObject()
    {
        var registry=Complete();var old=registry.Resolve(A);registry.ObserveSnapshot([],[]);Assert.False(registry.IsSelectable(A));Assert.Single(old.Members);Assert.Throws<RoomFlowException>(()=>registry.ResolveSelection([A]));
    }
    [Theory][InlineData(false)][InlineData(true)]
    public async Task ActualCoordinatorStreamingOwnershipSurvivesRefreshBeforeHealthAndInvalidatesFutureChoiceAfterStop(bool primeHealthCache)
    {
        var registry=Complete();var pipeline=new TestSessionPipeline();var coordinator=new SessionCoordinator(pipeline);int controls=0;
        var row=new ReceiverRowViewModel(Stereo(),()=>{},changed=>{if(changed.Selected)controls++;});row.Selected=true;
        Assert.Equal(SessionStartResult.Started,await coordinator.StartAsync(new([new(Pair,new(100,25))])));
        if(primeHealthCache)row.SetSessionActive(true); // The other case intentionally has no health update.
        var c=new ReceiverId("synthetic-c");var replacement=Stereo() with{DisplayName="Updated pair",Members=[A,c]};
        registry.ObserveSnapshot([Single(A),Single(c),replacement],[Physical(A,2),Physical(c,2)]);
        row.Refresh(replacement,coordinator.Snapshot);row.SetCatalogSelectable(registry.IsSelectable(Pair));
        Assert.True(row.Selected);Assert.Equal("Synthetic pair",row.DisplayName);row.IndividualVolume=65;Assert.Equal(1,controls);Assert.Contains("original targets",row.Status);
        await coordinator.StopAsync();row.ReconcileSessionSelection(coordinator.Snapshot);
        Assert.True(registry.IsSelectable(Pair));Assert.False(row.Selected);Assert.Equal("Updated pair",row.DisplayName);
        row.Selected=true;Assert.True(row.Selected);await coordinator.CloseAsync();
    }
    [Fact]public async Task CosmeticRefreshBeforeFirstHealthKeepsLiveSelectionAndDoesNotRequireReselectionAfterStop()
    {
        var coordinator=new SessionCoordinator(new TestSessionPipeline());var row=new ReceiverRowViewModel(Stereo(),()=>{},_=>{});row.Selected=true;
        await coordinator.StartAsync(new([new(Pair,new(100,25))]));row.Refresh(Stereo() with{DisplayName="Renamed same targets"},coordinator.Snapshot);Assert.True(row.Selected);Assert.Equal("Renamed same targets",row.DisplayName);
        await coordinator.StopAsync();row.ReconcileSessionSelection(coordinator.Snapshot);Assert.True(row.Selected);await coordinator.CloseAsync();
    }
    [Fact]public void IndependentCatalogStillRejectsPhysicalOverlap()
    {
        IReceiverCatalog catalog=new Overlap();Assert.Throws<RoomFlowException>(()=>catalog.ResolveSelection([A,Pair]));
    }
    private sealed class Overlap:IReceiverCatalog{public ResolvedReceiver Resolve(ReceiverId id)=>id==A?new(Single(A),[Physical(A)]):new(Stereo(),[Physical(A),Physical(B)]);}
}
