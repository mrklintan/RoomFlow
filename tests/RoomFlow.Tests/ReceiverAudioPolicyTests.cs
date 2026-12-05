using System.Collections.Immutable;
using RoomFlow.AirPlay.Runtime;
using RoomFlow.Core;
namespace RoomFlow.Tests;
public sealed class ReceiverAudioPolicyTests
{
 private static ReceiverDescriptor Descriptor(ReceiverKind kind,string bits)=>new(new("synthetic"),"Synthetic",["192.0.2.1"],ImmutableDictionary<string,ushort>.Empty,kind,ImmutableDictionary<string,string>.Empty.Add("features",bits),DateTimeOffset.UnixEpoch);
 [Theory][InlineData(ReceiverKind.Unknown)][InlineData(ReceiverKind.Speaker)][InlineData(ReceiverKind.Television)]
 public void ActualPlanRequiresPositiveBufferedAndPtpForEveryKind(ReceiverKind kind){Assert.Equal(ReceiverAudioPolicy.BufferedPtp,ReceiverAudioPolicy.RequireBufferedPtp(Descriptor(kind,"0x0,0x300")));foreach(string bits in new[]{"0x0,0x100","0x0,0x200","0","bad"}){var error=Assert.Throws<RoomFlowException>(()=>ReceiverAudioPolicy.RequireBufferedPtp(Descriptor(kind,bits)));Assert.Equal(ErrorCode.UnsupportedReceiver,error.Code);Assert.Equal(ReceiverAudioRoute.AdvertisedFeaturesRejected,error.Preparation!.AudioRoute);}}
 [Fact]public void AuthoritativeAirPlayCapabilityCannotBeErasedOrGrantedByMergedRaopOrFriendlyKind(){var d=Descriptor(ReceiverKind.Unknown,"0");var service=new ServiceAdvertisement("_airplay._tcp.local.","Synthetic","synthetic.local",1,7000,["192.0.2.1"],ImmutableDictionary<string,string>.Empty.Add("features","0x0,0x300"),DateTimeOffset.UnixEpoch,DateTimeOffset.MaxValue);Assert.Equal(ReceiverAudioPolicy.BufferedPtp,ReceiverAudioPolicy.RequireBufferedPtp(d with{Services=[service]}));Assert.Throws<RoomFlowException>(()=>ReceiverAudioPolicy.RequireBufferedPtp(d with{Services=[service,service with{Txt=ImmutableDictionary<string,string>.Empty}]}));Assert.Throws<RoomFlowException>(()=>ReceiverAudioPolicy.RequireBufferedPtp(d with{Services=[service],ConflictingIdentity=true}));}
}
