using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using RoomFlow.Core;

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
            // Only equal values are promoted into the aggregate. Raw per-adapter service data is retained.
            var merged = services.SelectMany(s => s.Txt).GroupBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Select(v => v.Value).Distinct(StringComparer.Ordinal).Count() == 1)
                .ToImmutableDictionary(g => g.Key, g => g.First().Value, StringComparer.OrdinalIgnoreCase);
            string? model = merged.GetValueOrDefault("model") ?? merged.GetValueOrDefault("am");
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
            bool conflicts = services.Any(s => Identity(s).Conflict) || services.GroupBy(s => (s.ServiceType, s.InterfaceIndex, s.Instance))
                .Any(g => g.Select(s => s.Host + ":" + s.Port).Distinct().Count() > 1) ||
                services.SelectMany(s => s.Txt).Where(p => GroupKeys.Contains(p.Key, StringComparer.OrdinalIgnoreCase))
                    .GroupBy(p => p.Key, StringComparer.OrdinalIgnoreCase).Any(g => g.Select(p => p.Value).Distinct().Count() > 1);
            var kind = model?.StartsWith("AppleTV", StringComparison.OrdinalIgnoreCase) == true ? ReceiverKind.Television :
                model?.StartsWith("AudioAccessory", StringComparison.OrdinalIgnoreCase) == true ? ReceiverKind.Speaker : ReceiverKind.Unknown;
            return new ReceiverDescriptor(new(group.Key), name, services.SelectMany(s => s.Addresses).Distinct().Order().ToImmutableArray(),
                ports, kind, merged, services.Max(s => s.LastSeen))
            { Services = services, IdentityEvidence = identity.Evidence, Capabilities = capabilities, ConflictingIdentity = conflicts };
        }).OrderBy(r => r.Id.Value, StringComparer.Ordinal).ToImmutableArray();
    }

    public static ImmutableArray<LogicalReceiver> Logical(IEnumerable<ReceiverDescriptor> receivers)
    {
        var result = ImmutableArray.CreateBuilder<LogicalReceiver>();
        var candidates = new Dictionary<string, List<ReceiverDescriptor>>(StringComparer.Ordinal);
        foreach (var receiver in receivers)
        {
            string? tsid = receiver.Capabilities?.GroupFields.GetValueOrDefault("tsid");
            if (!receiver.ConflictingIdentity && receiver.IdentityEvidence != ReceiverIdentityEvidence.UnresolvedService &&
                receiver.Capabilities?.Model?.StartsWith("AudioAccessory", StringComparison.OrdinalIgnoreCase) == true && Guid.TryParse(tsid, out var group) && group != Guid.Empty)
            {
                string key = group.ToString("D");
                if (!candidates.TryGetValue(key, out var members)) candidates[key] = members = [];
                members.Add(receiver);
            }
            else result.Add(new(receiver.Id, receiver.DisplayName, [receiver.Id], false, GroupEvidence.Unknown)
            { Grouping = receiver.ConflictingIdentity ? ReceiverGrouping.ConflictingGroup : ReceiverGrouping.Single,
                Status = receiver.ConflictingIdentity ? "Conflicting advertisements; grouping is uncertain." :
                    receiver.IdentityEvidence == ReceiverIdentityEvidence.UnresolvedService ? "No stable identity; audio support is not verified." : "Discovered; audio support is not verified." });
        }
        foreach (var (id, members) in candidates)
        {
            var state = members.Count == 2 ? ReceiverGrouping.AdvertisedPair : members.Count == 1 ? ReceiverGrouping.IncompletePair : ReceiverGrouping.ConflictingGroup;
            result.Add(new(new("stereo-advertisement:" + id), string.Join(" + ", members.Select(m => m.DisplayName)),
                members.Select(m => m.Id).OrderBy(i => i.Value).ToImmutableArray(), false, GroupEvidence.ProtocolAdvertisement)
            { Grouping = state, Status = state == ReceiverGrouping.AdvertisedPair ? "Advertised stereo pair; channels and transport are not verified." :
                state == ReceiverGrouping.IncompletePair ? "One group member discovered; pairing is not confirmed." : "More than two group members; a stereo pair is not confirmed." });
        }
        return result.OrderBy(r => r.Id.Value).ToImmutableArray();
    }
}
