using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using RoomFlow.AirPlay.Containment;

namespace RoomFlow.AirPlay.OfflineMf;

public sealed record OfflineMfManifest(int Version, string Source, string Workspace, string WindowsBuild,
    string Helper, string Supervisor, string LaunchProfile, uint CreationFlags, int WireFrameBytes, int Frames,
    int MeasurementsVersion, int Lifecycles, string InputSha256, int InertContractVersion, string[] Policies, ContainmentFile[] Files);

// File inspection only. Holds every exact payload byte without write/delete sharing until cleanup.
public sealed class OfflineMfPackage : IDisposable
{
    private readonly List<FileStream> _locks = [];
    public OfflineMfManifest Manifest { get; }
    public string ManifestHash { get; }
    public string DirectoryPath { get; }
    public string HelperPath => Path.Combine(DirectoryPath, Manifest.Helper);
    public OfflineMfPackage(string manifest, string hash, string source)
    {
        try
        {
            if (hash.Length != 64 || source.Length != 40 || !hash.All(Uri.IsHexDigit) || !source.All(Uri.IsHexDigit)) throw Invalid();
            manifest = Path.GetFullPath(manifest); DirectoryPath = Path.GetDirectoryName(manifest)!; RejectReparse(manifest);
            var stream = Open(manifest); if (stream.Length is <= 0 or > 131072) throw Invalid();
            byte[] json = new byte[(int)stream.Length]; stream.ReadExactly(json);
            ManifestHash = Convert.ToHexString(SHA256.HashData(json)); if (!ManifestHash.Equals(hash, StringComparison.OrdinalIgnoreCase)) throw Invalid();
            using (var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 4 })) RejectDuplicateKeys(document.RootElement);
            Manifest = JsonSerializer.Deserialize<OfflineMfManifest>(json, new JsonSerializerOptions
            { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, RespectRequiredConstructorParameters = true }) ?? throw Invalid();
            if (Manifest.Version != 3 || !Manifest.Source.Equals(source, StringComparison.OrdinalIgnoreCase) || Manifest.Helper != "roomflow-offline-mf.exe" ||
                Manifest.Supervisor != "RoomFlow.OfflineMf.exe" || Manifest.WindowsBuild != Environment.OSVersion.VersionString ||
                Manifest.LaunchProfile != InertLaunchContract.Profile || Manifest.CreationFlags != InertLaunchContract.CreationFlags ||
                Manifest.WireFrameBytes != 65536 || Manifest.Frames != 8 || Manifest.Files.Length is < 3 or > 512 ||
                Manifest.InertContractVersion != OfflineMfInertContract.Version || !Manifest.Policies.SequenceEqual(Enum.GetValues<OfflineMfCase>().Select(OfflineMfInertContract.Policy)) ||
                Manifest.MeasurementsVersion != OfflineMfMeasurements.Version || Manifest.Lifecycles != OfflineMfMeasurements.LifecycleCount ||
                Manifest.InputSha256 != OfflineMfInput.ExpectedSha256 || !Path.IsPathFullyQualified(Manifest.Workspace)) throw Invalid();
            PinnedContainmentPackage.RequireWithin(DirectoryPath, Path.Combine(Manifest.Workspace, "artifacts", "run", "offline-mf"));
            if (!DirectoryPath.Equals(Path.GetFullPath(Path.Combine(Manifest.Workspace, "artifacts", "run", "offline-mf", Manifest.Source, "win-x64")), StringComparison.OrdinalIgnoreCase)) throw Invalid();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase); long total = 0;
            foreach (var f in Manifest.Files)
            {
                if (Path.IsPathRooted(f.Path) || f.Path.Contains(':') || f.Path.Split('/', '\\').Any(p => p is "" or "." or "..") || f.Bytes < 0 || f.Sha256.Length != 64) throw Invalid();
                string path = Path.GetFullPath(Path.Combine(DirectoryPath, f.Path)); PinnedContainmentPackage.RequireWithin(path, DirectoryPath); RejectReparse(path);
                if (!names.Add(path) || (total = checked(total + f.Bytes)) > 512L * 1024 * 1024) throw Invalid();
                var file = Open(path); if (file.Length != f.Bytes || Convert.ToHexString(SHA256.HashData(file)) != f.Sha256) throw Invalid();
            }
            if (!names.Contains(HelperPath) || !names.Contains(Path.Combine(DirectoryPath, Manifest.Supervisor)) ||
                !names.Contains(Path.Combine(DirectoryPath, "RoomFlow.OfflineMf.dll")) || !names.Contains(Path.Combine(DirectoryPath, "RoomFlow.AirPlay.dll"))) throw Invalid();
            var actual = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var stack = new Stack<string>(); stack.Push(DirectoryPath); int entries = 0;
            while (stack.TryPop(out var directory)) foreach (var path in Directory.EnumerateFileSystemEntries(directory))
            { if (++entries > 1024) throw Invalid(); RejectReparse(path); if (Directory.Exists(path)) stack.Push(path); else if (path != manifest) actual.Add(path); }
            if (!actual.SetEquals(names)) throw Invalid();
        }
        catch { Dispose(); throw Invalid(); }
    }
    public string Evidence(string path)
    {
        path = Path.GetFullPath(path); PinnedContainmentPackage.RequireWithin(path, Path.Combine(Manifest.Workspace, "artifacts", "offline-mf-evidence")); RejectReparse(path);
        if (Directory.Exists(path) || File.Exists(path)) throw Invalid(); Directory.CreateDirectory(path); return path;
    }
    private FileStream Open(string path) { var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read); _locks.Add(f); return f; }
    private static void RejectDuplicateKeys(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array) foreach (var value in element.EnumerateArray()) RejectDuplicateKeys(value);
        if (element.ValueKind != JsonValueKind.Object) return;
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!names.Add(property.Name)) throw Invalid();
            RejectDuplicateKeys(property.Value);
        }
    }
    private static void RejectReparse(string path)
    {
        if (!ProcessAccountingContract.IsLocalImagePath(path) || new DriveInfo(Path.GetPathRoot(path)!).DriveType != DriveType.Fixed) throw Invalid();
        for (string? p = path; p is not null; p = Path.GetDirectoryName(p)) if ((File.Exists(p) || Directory.Exists(p)) && (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0) throw Invalid();
    }
    private static InvalidDataException Invalid() => new("Offline MF package rejected.");
    public void Dispose() { foreach (var f in _locks) f.Dispose(); _locks.Clear(); }
}
