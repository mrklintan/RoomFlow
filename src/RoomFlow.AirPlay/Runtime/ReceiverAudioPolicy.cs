using RoomFlow.AirPlay.Discovery;
using RoomFlow.Core;
namespace RoomFlow.AirPlay.Runtime;
// Device names/kinds never grant a timing bypass. Actual /info and clock evidence
// revalidate this advertised plan in the pinned native host before playback.
public static class ReceiverAudioPolicy
{
    public const ulong BufferedPtp=(1UL<<40)|(1UL<<41);
    public static ulong RequireBufferedPtp(ReceiverDescriptor receiver)
    {
        var services=receiver.Services.Where(service=>service.ServiceType.Equals("_airplay._tcp.local.",StringComparison.OrdinalIgnoreCase)).ToArray();
        var values=services.Length==0?[ReceiverProjection.ParseFeatures(receiver.AdvertisedCapabilities.GetValueOrDefault("features")??receiver.AdvertisedCapabilities.GetValueOrDefault("ft"))]:services.Select(service=>ReceiverProjection.ParseFeatures(service.Txt.GetValueOrDefault("features")??service.Txt.GetValueOrDefault("ft"))).ToArray();
        if(receiver.ConflictingIdentity||values.Length==0||values.Any(value=>value is null||(value.Value&BufferedPtp)!=BufferedPtp))throw new RoomFlowException(ErrorCode.UnsupportedReceiver,"This receiver does not advertise the required buffered audio and PTP timing support. Playback has not started."){Preparation=new(PreparationStage.RequestValidation,PreparationFailureKind.InvalidRequest,AudioRoute:ReceiverAudioRoute.AdvertisedFeaturesRejected)};
        return values[0]!.Value;
    }
}
