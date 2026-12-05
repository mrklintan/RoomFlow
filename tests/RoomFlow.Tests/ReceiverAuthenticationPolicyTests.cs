using System.Collections.Immutable;
using RoomFlow.AirPlay.Runtime;
using RoomFlow.Core;
namespace RoomFlow.Tests;
public sealed class ReceiverAuthenticationPolicyTests
{
 [Theory]
 [InlineData("0x0,0x10000","0x0",null,null,null,ReceiverAuthorizationMode.EncryptedSession)]
 [InlineData("0x0,0x800","0x0",null,null,null,ReceiverAuthorizationMode.EncryptedSession)]
 [InlineData("0x0,0x10000","0x8",null,null,null,ReceiverAuthorizationMode.PinSetup)]
 [InlineData("0x0,0x10000","0x200",null,null,null,ReceiverAuthorizationMode.PinSetup)]
 [InlineData("0x0,0x10000","0x80",null,null,null,ReceiverAuthorizationMode.Blocked)]
 [InlineData("0x0,0x10000","0x0","true",null,null,ReceiverAuthorizationMode.Blocked)]
 [InlineData("0x0,0x10000","0x0",null,"1",null,ReceiverAuthorizationMode.Blocked)]
 [InlineData("0x0,0x10000","0x0",null,null,"2",ReceiverAuthorizationMode.Blocked)]
 [InlineData("bad","0x0",null,null,null,ReceiverAuthorizationMode.Blocked)]
 [InlineData("0x0","0x0",null,null,null,ReceiverAuthorizationMode.Blocked)]
 public void ScreenlessSessionRequiresCapabilitiesAndNoContradictorySecurity(string features,string flags,string? password,string? acl,string? act,ReceiverAuthorizationMode expected)
 {
  var properties=ImmutableDictionary<string,string>.Empty.Add("features",features).Add("sf",flags);
  if(password is not null)properties=properties.Add("pw",password);if(acl is not null)properties=properties.Add("acl",acl);if(act is not null)properties=properties.Add("act",act);
  Assert.Equal(expected,ReceiverAuthenticationPolicy.Select(Receiver(properties)).Mode);
 }
 [Fact]public void AdvertisedPinSelectsSetupWithoutInventingAnAppleOnlyScreenType(){var properties=ImmutableDictionary<string,string>.Empty.Add("features","0x0,0x10000").Add("sf","0x8");Assert.Equal(ReceiverAuthorizationMode.PinSetup,ReceiverAuthenticationPolicy.Select(Receiver(properties) with{Kind=ReceiverKind.Television}).Mode);Assert.Equal(ReceiverAuthorizationMode.PinSetup,ReceiverAuthenticationPolicy.Select(Receiver(properties)).Mode);}
 [Fact]public void ConflictingInterfacesCannotDropPasswordRestrictionsDuringAggregation()
 {
  var open=ImmutableDictionary<string,string>.Empty.Add("features","0x0,0x10000").Add("sf","0x0");
  ServiceAdvertisement Advertisement(ImmutableDictionary<string,string> properties,int adapter)=>new("_airplay._tcp.local.","Synthetic","synthetic.local.",adapter,7000,["192.0.2.1"],properties,DateTimeOffset.UnixEpoch,DateTimeOffset.MaxValue);
  var receiver=Receiver(open) with{Services=[Advertisement(open,1),Advertisement(open.SetItem("sf","0x80"),2)]};
  Assert.Equal(ReceiverAuthorizationMode.Blocked,ReceiverAuthenticationPolicy.Select(receiver).Mode);
 }
 private static ReceiverDescriptor Receiver(ImmutableDictionary<string,string> properties)=>new(new("synthetic"),"Synthetic",["192.0.2.1"],ImmutableDictionary<string,ushort>.Empty,ReceiverKind.Speaker,properties,DateTimeOffset.UnixEpoch);
}
