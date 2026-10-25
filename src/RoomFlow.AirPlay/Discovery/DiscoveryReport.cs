using System.Text.Json;
using RoomFlow.Core;

namespace RoomFlow.AirPlay.Discovery;

/// <summary>Positive allowlist. No peer name, address, TXT value, model, or identifier is exported verbatim.</summary>
public static class DiscoveryReport
{
    public static string Sanitize(IEnumerable<ReceiverDescriptor> input, DiscoveryStatistics statistics)
    {
        var receivers = input.OrderBy(r => r.Id.Value, StringComparer.Ordinal).ToArray();
        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        string Alias(string category, string value)
        {
            string key = category + ":" + value;
            if (!aliases.TryGetValue(key, out var alias)) aliases[key] = alias = category + "-" + (aliases.Count + 1);
            return alias;
        }
        // Aliases last only for this export; no stable hash of private identifiers is published.
        var devices = receivers.Select(r => new
        {
            id = Alias("receiver", r.Id.Value), identityEvidence = r.IdentityEvidence.ToString(), kind = r.Kind.ToString(),
            conflict = r.ConflictingIdentity,
            featureBits = r.Capabilities?.FeatureBits?.ToString("X16"),
            bufferedAudioAdvertised = r.Capabilities?.BufferedAudioAdvertised, ptpAdvertised = r.Capabilities?.PtpAdvertised,
            modelAlias = r.Capabilities?.Model is { } model ? Alias("model", model) : null,
            softwareAlias = r.Capabilities?.SoftwareVersion is { } software ? Alias("software", software) : null,
            groupFields = r.Capabilities?.GroupFields.Where(p => KnownKeys.Contains(p.Key)).OrderBy(p => p.Key, StringComparer.Ordinal).ToDictionary(p => p.Key.ToLowerInvariant(),
                p => Alias("group-value", p.Value)),
            services = r.Services.Select(s => new
            {
                type = s.ServiceType.Equals("_airplay._tcp.local.", StringComparison.OrdinalIgnoreCase) ? "airplay" : "raop",
                instance = Alias("service", s.Instance), host = Alias("host", s.Host),
                adapter = Alias("adapter", s.InterfaceIndex.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                port = s.Port, addresses = s.Addresses.Select(a => Alias("address", a)).ToArray(), txtKeyCount = s.Txt.Count,
                knownTxtKeys = s.Txt.Keys.Where(k => KnownKeys.Contains(k)).Select(k => k.ToLowerInvariant()).Order().ToArray()
            }).ToArray()
        }).ToArray();
        var logical = ReceiverProjection.Logical(receivers).Select(r => new
        {
            id = Alias("logical", r.Id.Value), members = r.Members.Select(m => Alias("receiver", m.Value)).ToArray(),
            grouping = r.Grouping.ToString(), evidence = r.GroupEvidence.ToString(), stereoConfirmed = r.StereoConfirmed
        }).ToArray();
        return JsonSerializer.Serialize(new { schemaVersion = 1, utc = DateTimeOffset.UtcNow,
            scope = "Discovery advertisements only. Pairing, audio and stereo transport have not been tested.", statistics, devices, logical },
            new JsonSerializerOptions { WriteIndented = true });
    }

    private static readonly HashSet<string> KnownKeys = new(StringComparer.OrdinalIgnoreCase)
    { "deviceid", "model", "am", "features", "ft", "srcvers", "vs", "tsid", "gid", "pgid", "igl", "gcgl", "pgcgl", "gpn", "hgid", "hmid", "psi" };

    public static string RawLocal(IEnumerable<ReceiverDescriptor> receivers, DiscoveryStatistics statistics) =>
        JsonSerializer.Serialize(new { scope = "PRIVATE LOCAL LAN DATA. DO NOT UPLOAD.", statistics, receivers,
            logical = ReceiverProjection.Logical(receivers) }, new JsonSerializerOptions { WriteIndented = true });

    public static string ValidateRawDestination(string path)
    {
        string full = Path.GetFullPath(path);
        var directory = new DirectoryInfo(Path.GetDirectoryName(full)!);
        if (!directory.Exists) throw new ArgumentException("Raw output parent directory must already exist.");
        for (DirectoryInfo? current = directory; current is not null; current = current.Parent)
        {
            if ((current.Attributes & FileAttributes.ReparsePoint) != 0 ||
                Directory.Exists(Path.Combine(current.FullName, ".git")) || File.Exists(Path.Combine(current.FullName, ".git")))
                throw new ArgumentException("Raw LAN output must be outside Git trees and redirected directories.");
        }
        if (File.Exists(full)) throw new ArgumentException("Raw output must be a new file.");
        return full;
    }
}
