using System.Net;
namespace RoomFlow.Core;

// Compare preparation inputs, ignoring friendly names, TTL and LastSeen refreshes.
public static class ReceiverTargetSnapshot
{
    public static bool HasEndpoint(ReceiverDescriptor receiver) =>
        receiver.Ports.TryGetValue("_airplay._tcp.local.", out ushort port) && port != 0 &&
        receiver.Addresses.Any(address => IPAddress.TryParse(address, out var ip) && !IPAddress.IsLoopback(ip) &&
            !ip.Equals(IPAddress.Any) && !ip.Equals(IPAddress.IPv6Any) && !ip.IsIPv6Multicast &&
            !(ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && ip.GetAddressBytes()[0] is >=224 and <=239));
    public static bool Same(ResolvedReceiver a, ResolvedReceiver b) => Change(a,b)==ReceiverTargetChange.None;
    // Anonymous first differing input category. This classifies a rejected snapshot;
    // it never relaxes preparation identity/security/endpoint requirements.
    public static ReceiverTargetChange Change(ResolvedReceiver a, ResolvedReceiver b)
    {
        if(a.Logical.Id!=b.Logical.Id || a.Logical.Grouping!=b.Logical.Grouping || !a.Logical.Members.SequenceEqual(b.Logical.Members) || a.Members.Length!=b.Members.Length) return ReceiverTargetChange.LogicalMembership;
        foreach(var pair in a.Members.OrderBy(m=>m.Id.Value,StringComparer.Ordinal).Zip(b.Members.OrderBy(m=>m.Id.Value,StringComparer.Ordinal)))
        {
            var x=pair.First;var y=pair.Second;
            if(x.Id!=y.Id || x.Kind!=y.Kind || x.ConflictingIdentity!=y.ConflictingIdentity || x.ConflictingGroupMembership!=y.ConflictingGroupMembership || x.IdentityEvidence!=y.IdentityEvidence) return ReceiverTargetChange.IdentityOrKind;
            if(!x.Addresses.Order(StringComparer.Ordinal).SequenceEqual(y.Addresses.Order(StringComparer.Ordinal)) || !x.Ports.OrderBy(p=>p.Key,StringComparer.Ordinal).SequenceEqual(y.Ports.OrderBy(p=>p.Key,StringComparer.Ordinal))) return ReceiverTargetChange.EndpointInventory;
            if(!TargetProperties(x).SequenceEqual(TargetProperties(y))) return ReceiverTargetChange.AuthenticationAdvertisement;
            if(!x.Services.Select(ServiceKey).Order(StringComparer.Ordinal).SequenceEqual(y.Services.Select(ServiceKey).Order(StringComparer.Ordinal))) return ReceiverTargetChange.ServiceAdvertisement;
        }
        return ReceiverTargetChange.None;
    }
    private static readonly string[] TargetKeys = ["deviceid", "model", "am", "features", "ft", "sf", "flags", "pw", "acl", "act"];
    private static IEnumerable<KeyValuePair<string,string>> TargetProperties(ReceiverDescriptor receiver) => receiver.AdvertisedCapabilities.Where(p=>TargetKeys.Contains(p.Key,StringComparer.OrdinalIgnoreCase)).Select(p=>new KeyValuePair<string,string>(p.Key,ReceiverStatusFlags.ComparisonValue(p.Key,p.Value))).OrderBy(p=>p.Key,StringComparer.Ordinal);
    // Length-delimited fields avoid ambiguous concatenation of untrusted TXT data.
    private static string ServiceKey(ServiceAdvertisement service)
    {
        IEnumerable<string> fields = new[] { service.ServiceType, service.Host, service.Port.ToString(System.Globalization.CultureInfo.InvariantCulture), service.InterfaceIndex.ToString(System.Globalization.CultureInfo.InvariantCulture) }
            .Concat(service.Addresses.Order(StringComparer.Ordinal)).Concat(service.Txt.Where(p => TargetKeys.Contains(p.Key, StringComparer.OrdinalIgnoreCase)).OrderBy(p => p.Key, StringComparer.Ordinal).SelectMany(p => new[] { p.Key, ReceiverStatusFlags.ComparisonValue(p.Key,p.Value) }));
        return string.Concat(fields.Select(value => value.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + value));
    }
}
