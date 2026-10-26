using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RoomFlow.AirPlay.Containment;

public sealed record ContainmentFile(string Path, long Bytes, string Sha256);
public sealed record ContainmentManifest(int Version, string SourceCommit, string WorkspaceRoot,
    string Executable, ContainmentFile[] Files, string WindowsBuild, int AccountingSchema, string InspectionPolicy, string LaunchProfile, uint HelperCreationFlags, int HelperSubsystem, string[]? CasePolicies = null);

// Holds every reviewed payload open without write/delete sharing until owned cleanup.
// This is file validation only; constructing it never starts an executable.
public sealed class PinnedContainmentPackage : IDisposable
{
    private readonly List<FileStream> _locks = [];
    public string DirectoryPath { get; }
    public string ExecutablePath { get; }
    public ContainmentManifest Manifest { get; }
    public string ManifestSha256 { get; }

    public PinnedContainmentPackage(string manifestPath, string expectedManifestHash, string expectedSource)
    {
        ManifestSha256 = expectedManifestHash;
        if (!IsHex(expectedManifestHash, 64) || !IsHex(expectedSource, 40)) throw Invalid();
        manifestPath = Path.GetFullPath(manifestPath);
        RejectReparsePath(manifestPath);
        DirectoryPath = Path.GetDirectoryName(manifestPath)!;
        try
        {
            var manifestFile = OpenLocked(manifestPath);
            if (manifestFile.Length is <= 0 or > 131072) throw Invalid();
            byte[] json = new byte[(int)manifestFile.Length]; manifestFile.ReadExactly(json);
            if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(json), Convert.FromHexString(expectedManifestHash))) throw Invalid();
            Manifest = JsonSerializer.Deserialize<ContainmentManifest>(json, new JsonSerializerOptions
            { MaxDepth = 8, PropertyNameCaseInsensitive = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow }) ?? throw Invalid();
            if (Manifest.Version != ContainmentCasePolicy.ManifestVersion || !ContainmentCasePolicy.ValidManifestPolicies(Manifest.CasePolicies) || Manifest.AccountingSchema != ProcessAccountingContract.Schema ||
                Manifest.LaunchProfile != InertLaunchContract.Profile || Manifest.HelperCreationFlags != InertLaunchContract.CreationFlags ||
                Manifest.HelperSubsystem != InertLaunchContract.Subsystem || Manifest.InspectionPolicy != ProcessAccountingContract.Policy || Manifest.SourceCommit != expectedSource || string.IsNullOrWhiteSpace(Manifest.WindowsBuild) ||
                Manifest.Files is null || Manifest.Files.Length is < 1 or > 512 ||
                !Path.IsPathFullyQualified(Manifest.WorkspaceRoot)) throw Invalid();
            RequireWithin(DirectoryPath, Path.Combine(Manifest.WorkspaceRoot, "artifacts", "run", "containment"));
            ExecutablePath = Resolve(Manifest.Executable);
            if (!string.Equals(Path.GetFileName(ExecutablePath), "RoomFlow.Containment.exe", StringComparison.OrdinalIgnoreCase)) throw Invalid();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            foreach (var file in Manifest.Files)
            {
                if (file is null || file.Bytes < 0 || !IsHex(file.Sha256, 64)) throw Invalid();
                string path = Resolve(file.Path);
                if (!names.Add(path)) throw Invalid();
                total = checked(total + file.Bytes);
                if (total > 512L * 1024 * 1024) throw Invalid();
                var handle = OpenLocked(path);
                if (handle.Length != file.Bytes || !CryptographicOperations.FixedTimeEquals(SHA256.HashData(handle), Convert.FromHexString(file.Sha256))) throw Invalid();
            }
            if (!names.Contains(ExecutablePath) || !names.Contains(Resolve("RoomFlow.Containment.dll")) ||
                !names.Contains(Resolve("RoomFlow.AirPlay.dll"))) throw Invalid();
            var actual = EnumerateBoundedFiles(DirectoryPath)
                .Where(p => !string.Equals(p, manifestPath, StringComparison.OrdinalIgnoreCase)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!names.SetEquals(actual)) throw Invalid();
        }
        catch
        {
            Dispose();
            throw Invalid(); // No raw paths/JSON or inner exception in user-visible diagnostics.
        }
    }

    public string RequireEvidenceDirectory(string path)
    {
        path = Path.GetFullPath(path);
        RequireWithin(path, Path.Combine(Manifest.WorkspaceRoot, "artifacts", "containment-evidence"));
        RejectReparsePath(path);
        if (System.IO.Directory.Exists(path) && System.IO.Directory.EnumerateFileSystemEntries(path).Any()) throw Invalid();
        System.IO.Directory.CreateDirectory(path);
        return path;
    }

    private string Resolve(string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.Contains(':') ||
            relative.Split('/', '\\').Any(p => p is "" or "." or "..")) throw Invalid();
        string path = Path.GetFullPath(Path.Combine(DirectoryPath, relative));
        RequireWithin(path, DirectoryPath); RejectReparsePath(path); return path;
    }

    public static void RequireWithin(string path, string root)
    {
        path = Path.GetFullPath(path); root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (path.StartsWith("\\\\", StringComparison.Ordinal) || !path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw Invalid();
    }

    private static void RejectReparsePath(string path)
    {
        if (!ProcessAccountingContract.IsLocalImagePath(path) || new DriveInfo(Path.GetPathRoot(path)!).DriveType != DriveType.Fixed) throw Invalid();
        for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
            if ((File.Exists(current) || System.IO.Directory.Exists(current)) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw Invalid();
    }

    private FileStream OpenLocked(string path)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        _locks.Add(stream); return stream;
    }

    private static IEnumerable<string> EnumerateBoundedFiles(string root)
    {
        var directories = new Stack<string>(); directories.Push(root); int count = 0;
        while (directories.Count > 0)
        {
            foreach (var path in System.IO.Directory.EnumerateFileSystemEntries(directories.Pop()))
            {
                if (++count > 1024) throw Invalid();
                var flags = File.GetAttributes(path);
                if ((flags & FileAttributes.ReparsePoint) != 0) throw Invalid();
                if ((flags & FileAttributes.Directory) != 0) directories.Push(path); else yield return path;
            }
        }
    }

    private static bool IsHex(string? value, int length) => value is not null && value.Length == length && value.All(Uri.IsHexDigit);
    private static InvalidDataException Invalid() => new("The containment package or evidence path is not the reviewed local package.");
    public void Dispose() { foreach (var stream in _locks) stream.Dispose(); _locks.Clear(); }
}
