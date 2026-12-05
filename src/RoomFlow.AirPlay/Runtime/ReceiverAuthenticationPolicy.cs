using System.Globalization;
using RoomFlow.AirPlay.Discovery;
using RoomFlow.Core;
namespace RoomFlow.AirPlay.Runtime;

public sealed record ReceiverAuthenticationDecision(ReceiverAuthorizationMode Mode, ulong Features, uint StatusFlags,
    bool PasswordRequired, byte AccessControl, byte AccessType, string Message);

// Advertisements select a protocol, never grant access. The receiver's verified
// handshake and actual HTTP/TLV errors remain authoritative; there is no retry
// from rejected saved credentials to a less restrictive authentication path.
public static class ReceiverAuthenticationPolicy
{
    internal static bool AdvertisementsConflict(IEnumerable<ServiceAdvertisement> advertisements)
    {
        var candidates=advertisements.Where(service=>service.ServiceType.Equals("_airplay._tcp.local.",StringComparison.OrdinalIgnoreCase)).Select(service=>Parse(service.Txt)).ToArray();
        return candidates.Length>1 && candidates.Any(candidate=>!SamePreparation(candidate,candidates[0]));
    }
    public const ulong SessionFeatures = (1UL << 43) | (1UL << 48);
    public static ReceiverAuthenticationDecision Select(ReceiverDescriptor receiver)
    {
        if (receiver.ConflictingIdentity) return Blocked("Conflicting receiver advertisements. Rescan before connecting.");
        var airplay = receiver.Services.Where(service => service.ServiceType.Equals("_airplay._tcp.local.", StringComparison.OrdinalIgnoreCase)).ToArray();
        var candidates = airplay.Length == 0 ? [Parse(receiver.AdvertisedCapabilities)] : airplay.Select(service => Parse(service.Txt)).ToArray();
        var first = candidates[0];
        if (candidates.Any(candidate => !SamePreparation(candidate,first))) return Blocked("Receiver authentication advertisements conflict. Rescan before connecting.");
        if (!first.Valid) return Blocked("Receiver authentication capabilities are missing or invalid.");
        if (first.Acl != 0 || first.Act != 0) return Blocked("The receiver advertises restricted Home or user access. RoomFlow will not change or bypass its access policy.");
        if (first.Password || (first.Flags & 0x80) != 0) return Blocked("The receiver requires an AirPlay password. This password authentication mode is not supported yet; access settings were not changed.");
        if ((first.Flags & 0x208) != 0)
        {
            return new(ReceiverAuthorizationMode.PinSetup, first.Features, first.Flags, false, first.Acl, first.Act, "Receiver PIN setup may be required. Start requests a PIN only after the receiver challenges this controller.");
        }
        if ((first.Features & SessionFeatures) != 0)
            return new(ReceiverAuthorizationMode.EncryptedSession, first.Features, first.Flags, false, first.Acl, first.Act, "Encrypted session authorization is available. Start connects without a setup PIN when no saved authorization exists.");
        return Blocked("This receiver does not advertise a supported encrypted authentication mode.");
    }
    public static ReceiverAuthorizationInfo Describe(IEnumerable<ReceiverDescriptor> members)
    {
        var decisions = members.Select(Select).ToArray();
        if (decisions.Length == 0) return new(ReceiverAuthorizationMode.Blocked, "Receiver information is unavailable.");
        var blocked = decisions.FirstOrDefault(decision => decision.Mode == ReceiverAuthorizationMode.Blocked);
        if (blocked is not null) return new(blocked.Mode, blocked.Message);
        if (decisions.Any(decision => decision.Mode == ReceiverAuthorizationMode.PinSetup)) return new(ReceiverAuthorizationMode.PinSetup, "This receiver advertises PIN authorization. Start uses saved authorization or asks for the receiver PIN when needed.");
        return new(ReceiverAuthorizationMode.EncryptedSession, "Start uses encrypted session authorization. No TV-style setup PIN is required by the current advertisements.");
    }
    private static ReceiverAuthenticationDecision Blocked(string message) => new(ReceiverAuthorizationMode.Blocked, 0, 0, false, 0, 0, message);
    private sealed record Parsed(bool Valid, ulong Features, uint Flags, bool Password, byte Acl, byte Act);
    private static bool SamePreparation(Parsed a,Parsed b) =>
        (a with{Flags=ReceiverStatusFlags.PreparationValue(a.Flags)}) == (b with{Flags=ReceiverStatusFlags.PreparationValue(b.Flags)});
    private static Parsed Parse(IReadOnlyDictionary<string,string> properties)
    {
        var features = ReceiverProjection.ParseFeatures(properties.GetValueOrDefault("features") ?? properties.GetValueOrDefault("ft"));
        bool sfValid = ReceiverStatusFlags.TryParse(properties.GetValueOrDefault("sf"), out uint sf), legacyValid = ReceiverStatusFlags.TryParse(properties.GetValueOrDefault("flags"), out uint flags);
        bool flagsValid = sfValid && legacyValid;
        bool pinFlagsAgree = !properties.ContainsKey("sf") || !properties.ContainsKey("flags") || ReceiverStatusFlags.PreparationValue(sf) == ReceiverStatusFlags.PreparationValue(flags);
        string password = properties.GetValueOrDefault("pw") ?? "false";
        bool passwordValid = bool.TryParse(password, out bool pw);
        bool aclValid = byte.TryParse(properties.GetValueOrDefault("acl") ?? "0", NumberStyles.None, CultureInfo.InvariantCulture, out byte acl);
        bool actValid = byte.TryParse(properties.GetValueOrDefault("act") ?? "0", NumberStyles.None, CultureInfo.InvariantCulture, out byte act);
        return new(features.HasValue && flagsValid && pinFlagsAgree && passwordValid && aclValid && actValid, features ?? 0, properties.ContainsKey("sf") ? sf : flags, pw, acl, act);
    }
}
