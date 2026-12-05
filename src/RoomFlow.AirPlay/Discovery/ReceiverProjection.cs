using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using RoomFlow.Core;
using RoomFlow.AirPlay.Runtime;

namespace RoomFlow.AirPlay.Discovery;

public static class ReceiverProjection
{
    private static readonly string[] GroupKeys = ["tsid", "gid", "pgid", "igl", "gcgl", "pgcgl", "gpn", "hgid", "hmid", "psi"];
    private static string? Mac(string? value)
    {
        if (value is null) return null;
        string compact = value.Replace(":", "").Replace("-", "");
        return compact.Length == 12 && compact.All(Uri.IsHexDigit) ? compact.ToUpperInvariant() : null;
    }
    private static (string Id, ReceiverIdentityEvidence Evidence, bool Conflict) Identity(ServiceAdvertisement service)
    {
        string? advertised = Mac(service.Txt.GetValueOrDefault("deviceid"));
        string? raop = service.ServiceType.Equals("_raop._tcp.local.", StringComparison.OrdinalIgnoreCase)
            ? Mac(service.Instance.Split('@')[0]) : null;
        if (advertised is not null) return ("device:" + advertised, ReceiverIdentityEvidence.AdvertisedDeviceId, raop is not null && raop != advertised);
        if (raop is not null) return ("device:" + raop, ReceiverIdentityEvidence.RaopInstanceId, false);
        string observed = service.InterfaceIndex + ":" + service.Instance.ToLowerInvariant();
        return ("observation:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(observed))),
            ReceiverIdentityEvidence.UnresolvedService, false);
    }

    public static ulong? ParseFeatures(string? value)
    {
        if (value is null || value.Length > 40) return null;
        var words = value.Split(',');
        if (words.Length is < 1 or > 2) return null;
        static bool Word(string text, out uint result)
        {
            text = text.Trim();
            if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) text = text[2..];
            return uint.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out result);
        }
        if (!Word(words[0], out uint low)) return null;
        if (words.Length == 1) return low;
        return Word(words[1], out uint high) ? ((ulong)high << 32) | low : null;
    }

    public static ImmutableArray<ReceiverDescriptor> Build(IEnumerable<ServiceAdvertisement> advertisements)
    {
        return advertisements.GroupBy(a => Identity(a).Id, StringComparer.Ordinal).Select(group =>
        {
            var services = group.OrderBy(a => a.ServiceType.Contains("_airplay", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(a => a.InterfaceIndex).ThenBy(a => a.Instance, StringComparer.Ordinal).ToImmutableArray();
            var first = services[0];
            var identity = Identity(first);
            // Only comparison-equivalent values are promoted. The sole status
            // exception is receiver-session activity; raw adapter data remains.
            var merged = services.SelectMany(s => s.Txt).GroupBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Select(v => ReceiverStatusFlags.ComparisonValue(g.Key,v.Value)).Distinct(StringComparer.Ordinal).Count() == 1)
                .ToImmutableDictionary(g => g.Key, g => g.First().Value, StringComparer.OrdinalIgnoreCase);
            var airplay = services.Where(s => s.ServiceType.Equals("_airplay._tcp.local.", StringComparison.OrdinalIgnoreCase)).ToArray();
            var airplayModels = airplay.Select(s => s.Txt.GetValueOrDefault("model") ?? s.Txt.GetValueOrDefault("am")).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            string? model = airplayModels.Length == 1 ? airplayModels[0] : merged.GetValueOrDefault("model") ?? merged.GetValueOrDefault("am");
            ulong? bits = ParseFeatures(merged.GetValueOrDefault("features") ?? merged.GetValueOrDefault("ft"));
            var groups = merged.Where(p => GroupKeys.Contains(p.Key, StringComparer.OrdinalIgnoreCase)).ToImmutableDictionary(StringComparer.OrdinalIgnoreCase);
            var capabilities = new ReceiverCapabilities(bits, model, merged.GetValueOrDefault("srcvers") ?? merged.GetValueOrDefault("vs"),
                bits.HasValue ? (bits & (1UL << 40)) != 0 : null, bits.HasValue ? (bits & (1UL << 41)) != 0 : null, groups);
            string name = first.Instance;
            string suffix = "." + first.ServiceType;
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) name = name[..^suffix.Length];
            if (first.ServiceType.StartsWith("_raop", StringComparison.OrdinalIgnoreCase) && name.Contains('@')) name = name[(name.IndexOf('@') + 1)..];
            name = new string(name.Select(c => char.IsControl(c) ? ' ' : c).Take(128).ToArray());
            var ports = services.GroupBy(s => s.ServiceType, StringComparer.OrdinalIgnoreCase).Where(g => g.Select(s => s.Port).Distinct().Count() == 1)
                .ToImmutableDictionary(g => g.Key, g => g.First().Port, StringComparer.OrdinalIgnoreCase);
            string[] securityKeys = ["model", "am"];
            bool securityConflict = ReceiverAuthenticationPolicy.AdvertisementsConflict(airplay) || airplayModels.Length > 1 || airplay.SelectMany(s => s.Txt).Where(p => securityKeys.Contains(p.Key, StringComparer.OrdinalIgnoreCase))
                .GroupBy(p => p.Key, StringComparer.OrdinalIgnoreCase).Any(g => g.Select(p => p.Value).Distinct(StringComparer.Ordinal).Count() > 1);
            bool conflicts = securityConflict || airplay.Select(s => s.Host.ToLowerInvariant() + ":" + s.Port).Distinct().Count() > 1 || services.Any(s => Identity(s).Conflict) || services.GroupBy(s => (s.ServiceType, s.InterfaceIndex, s.Instance))
                .Any(g => g.Select(s => s.Host + ":" + s.Port).Distinct().Count() > 1);
            bool groupConflict =
                services.SelectMany(s => s.Txt).Where(p => GroupKeys.Contains(p.Key, StringComparer.OrdinalIgnoreCase))
                    .GroupBy(p => p.Key, StringComparer.OrdinalIgnoreCase).Any(g => g.Select(p => p.Value).Distinct().Count() > 1);
            var kind = model?.StartsWith("AppleTV", StringComparison.OrdinalIgnoreCase) == true ? ReceiverKind.Television :
                model?.StartsWith("AudioAccessory", StringComparison.OrdinalIgnoreCase) == true ? ReceiverKind.Speaker : ReceiverKind.Unknown;
            return new ReceiverDescriptor(new(group.Key), name, services.SelectMany(s => s.Addresses).Distinct().Order().ToImmutableArray(),
                ports, kind, merged, services.Max(s => s.LastSeen))
            { Services = services, IdentityEvidence = identity.Evidence, Capabilities = capabilities, ConflictingIdentity = conflicts, ConflictingGroupMembership = groupConflict };
        }).OrderBy(r => r.Id.Value, StringComparer.Ordinal).ToImmutableArray();
    }

    private static string PairName(List<ReceiverDescriptor> members)
    {
        // gpn is presentation metadata only; tsid and stable member identities
        // still govern membership. Conflicting names never choose a winner.
        var names = members.Select(member => member.Capabilities?.GroupFields.GetValueOrDefault("gpn"))
            .Select(name => name is null ? "" : new string(name.Select(c => char.IsControl(c) ? ' ' : c).Take(128).ToArray()).Trim())
            .Distinct(StringComparer.Ordinal).ToArray();
        return names.Length == 1 && names[0].Length > 0 ? names[0] : string.Join(" + ", members.OrderBy(m => m.Id.Value, StringComparer.Ordinal).Select(m => m.DisplayName));
    }

    public static ImmutableArray<LogicalReceiver> Logical(IEnumerable<ReceiverDescriptor> receivers)
    {
        var result = ImmutableArray.CreateBuilder<LogicalReceiver>();
        var candidates = new Dictionary<string, List<ReceiverDescriptor>>(StringComparer.Ordinal);
        foreach (var receiver in receivers)
        {
            string? tsid = receiver.Capabilities?.GroupFields.GetValueOrDefault("tsid");
            bool groupedSpeaker = receiver.Capabilities?.Model?.StartsWith("AudioAccessory", StringComparison.OrdinalIgnoreCase) == true &&
                (receiver.ConflictingGroupMembership || Guid.TryParse(tsid, out var advertisedGroup) && advertisedGroup != Guid.Empty);
            if (!receiver.ConflictingIdentity && !receiver.ConflictingGroupMembership && receiver.IdentityEvidence != ReceiverIdentityEvidence.UnresolvedService &&
                receiver.Capabilities?.Model?.StartsWith("AudioAccessory", StringComparison.OrdinalIgnoreCase) == true && Guid.TryParse(tsid, out var group) && group != Guid.Empty)
            {
                string key = group.ToString("D");
                if (!candidates.TryGetValue(key, out var members)) candidates[key] = members = [];
                members.Add(receiver);
            }
            result.Add(new(receiver.Id, receiver.DisplayName + (groupedSpeaker ? " (individual)" : ""), [receiver.Id], false, GroupEvidence.Unknown)
            { Grouping = receiver.ConflictingIdentity ? ReceiverGrouping.ConflictingGroup : ReceiverGrouping.Single,
                IsIndividualAlternative = groupedSpeaker,
                Status = receiver.ConflictingIdentity ? "Conflicting advertisements; grouping is uncertain." :
                    receiver.IdentityEvidence == ReceiverIdentityEvidence.UnresolvedService ? "No stable identity; audio support is not verified." :
                    groupedSpeaker ? "Individual endpoint alternative. Existing pairing is unchanged; independent acoustic output is not verified." : "Discovered; audio support is not verified." });
        }
        foreach (var (id, members) in candidates)
        {
            var state = members.Count == 2 ? ReceiverGrouping.AdvertisedPair : members.Count == 1 ? ReceiverGrouping.IncompletePair : ReceiverGrouping.ConflictingGroup;
            result.Add(new(new("stereo-advertisement:" + id), PairName(members),
                members.Select(m => m.Id).OrderBy(i => i.Value).ToImmutableArray(), false, GroupEvidence.ProtocolAdvertisement)
            { Grouping = state, Status = state == ReceiverGrouping.AdvertisedPair ? "Advertised stereo pair; channels and transport are not verified." :
                state == ReceiverGrouping.IncompletePair ? "One group member discovered; pairing is not confirmed." : "More than two group members; a stereo pair is not confirmed." });
        }
        return result.OrderBy(r => r.Id.Value).ToImmutableArray();
    }
}
