using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using RoomFlow.Core;

namespace RoomFlow.WindowsAudio;

public sealed record RoutingRoleSnapshot(AudioEndpointRole Role, string PreviousEndpoint);
public sealed record RoutingJournal(int Schema, Guid TransactionId, string CaptureEndpoint, RoutingRoleSnapshot[] Roles);

// The persistent journal precedes every default-output change. An exclusive owner file
// prevents a second RoomFlow instance from creating a competing routing transaction.
public sealed class WindowsAudioRouting(IWindowsAudioEndpoints endpoints, string journalDirectory,
    string? preferredVirtualEndpoint = null) : IAudioRouting, IAsyncDisposable
{
    private readonly SemaphoreSlim _serial = new(1, 1);
    private static readonly JsonSerializerOptions Json = new()
    {
        MaxDepth = 6,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true
    };
    private FileStream? _ownership;
    private RoutingJournal? _journal;
    private string? _journalHash;
    private bool _recoveryOnly;
    private bool _disposed;
    private string JournalPath => Path.Combine(journalDirectory, "routing-v1.json");

    public async Task<RoutingLease> PrepareAsync(CancellationToken cancellationToken)
    {
        await _serial.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return await Task.Run(() => PrepareCore(cancellationToken), CancellationToken.None).ConfigureAwait(false); }
        finally { _serial.Release(); }
    }

    private RoutingLease PrepareCore(CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_journal is not null) throw new RoomFlowException(ErrorCode.RoutingFailed, "Stop the current audio session before starting another.");
        token.ThrowIfCancellationRequested();
        AcquireOwnership();
        try
        {
            if (File.Exists(JournalPath))
                throw new RoomFlowException(ErrorCode.RestoreFailed, "A previous audio routing change needs to be restored before playback.");
            var candidates = endpoints.ListActiveOutputs().Where(IsVirtualOutput).ToArray();
            var selected = preferredVirtualEndpoint is null ?
                candidates.Length == 1 ? candidates[0] : null :
                candidates.SingleOrDefault(e => StringComparer.Ordinal.Equals(e.Id, preferredVirtualEndpoint));
            if (selected is null)
                throw new RoomFlowException(ErrorCode.RoutingFailed, candidates.Length == 0 ?
                    "Install or enable a virtual audio output, then select it in Audio setup." :
                    "Select the virtual audio output to use in Audio setup.");
            var roles = Enum.GetValues<AudioEndpointRole>().Select(role => new RoutingRoleSnapshot(role, endpoints.GetDefault(role))).ToArray();
            var journal = new RoutingJournal(1, Guid.NewGuid(), selected.Id, roles);
            Validate(journal);
            token.ThrowIfCancellationRequested();
            // Do not observe cancellation between durable journal publication and returning
            // the lease. The caller must receive ownership so its cleanup can restore it.
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(journal, Json);
            string temporary = JournalPath + "." + journal.TransactionId.ToString("N") + ".writing";
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(true);
            }
            File.Move(temporary, JournalPath, false);
            _journal = journal;
            _journalHash = Convert.ToHexString(SHA256.HashData(bytes));
            _recoveryOnly = false;
            return new(journal.TransactionId, journal.CaptureEndpoint);
        }
        catch
        {
            _ownership?.Dispose();
            _ownership = null;
            throw;
        }
    }

    public async Task CommitAsync(RoutingLease lease, CancellationToken cancellationToken)
    {
        await _serial.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Task.Run(() =>
            {
                var journal = RequireOwned(lease);
                foreach (var role in journal.Roles)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!StringComparer.Ordinal.Equals(endpoints.GetDefault(role.Role), role.PreviousEndpoint))
                        throw new RoomFlowException(ErrorCode.RoutingFailed, "The Windows audio output changed while playback was preparing.");
                }
                foreach (var role in journal.Roles)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!StringComparer.Ordinal.Equals(endpoints.GetDefault(role.Role), role.PreviousEndpoint))
                        throw new RoomFlowException(ErrorCode.RoutingFailed, "The Windows audio output changed before routing could finish.");
                    endpoints.SetDefault(role.Role, journal.CaptureEndpoint);
                    if (!StringComparer.Ordinal.Equals(endpoints.GetDefault(role.Role), journal.CaptureEndpoint))
                        throw new RoomFlowException(ErrorCode.RoutingFailed, "Windows did not confirm the requested audio output.");
                }
            }, CancellationToken.None).ConfigureAwait(false);
        }
        finally { _serial.Release(); }
    }

    public async Task RestoreAsync(RoutingLease lease, CancellationToken cancellationToken)
    {
        // Required restoration must finish even if the UI caller stops waiting.
        await _serial.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (_journal is null) return;
            await Task.Run(() => RestoreCore(lease), CancellationToken.None).ConfigureAwait(false);
        }
        finally { _serial.Release(); }
    }

    private void RestoreCore(RoutingLease lease)
    {
        var journal = RequireOwned(lease);
        List<Exception> failures = [];
        foreach (var role in journal.Roles)
        {
            try
            {
                // A later user/default-output change belongs to the user, never to this lease.
                if (StringComparer.Ordinal.Equals(endpoints.GetDefault(role.Role), journal.CaptureEndpoint))
                {
                    endpoints.SetDefault(role.Role, role.PreviousEndpoint);
                    if (!StringComparer.Ordinal.Equals(endpoints.GetDefault(role.Role), role.PreviousEndpoint))
                        throw new RoomFlowException(ErrorCode.RestoreFailed, "Windows did not confirm restoration of the previous audio output.");
                }
            }
            catch (Exception error) { failures.Add(error); }
        }
        if (failures.Count != 0)
            throw new RoomFlowException(ErrorCode.RestoreFailed, "Audio routing could not be restored completely. Use Restore audio to try again.");
        RequireOwned(lease);
        File.Delete(JournalPath);
        _journal = null;
        _journalHash = null;
        _recoveryOnly = false;
        _ownership!.Dispose();
        _ownership = null;
    }

    public async Task RecoverAsync(CancellationToken cancellationToken)
    {
        await _serial.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Task.Run(() =>
            {
                if (_journal is not null)
                {
                    if (!_recoveryOnly) throw new RoomFlowException(ErrorCode.RestoreFailed, "Stop the current audio session before restoring audio.");
                    RestoreCore(new(_journal.TransactionId, _journal.CaptureEndpoint));
                    return;
                }
                AcquireOwnership();
                try
                {
                    if (!File.Exists(JournalPath)) return;
                    byte[] bytes = ReadJournalBytes();
                    using var document = JsonDocument.Parse(bytes);
                    RejectDuplicateMembers(document.RootElement);
                    var journal = JsonSerializer.Deserialize<RoutingJournal>(bytes, Json) ?? throw new InvalidDataException("Invalid routing journal.");
                    Validate(journal);
                    _journal = journal;
                    _journalHash = Convert.ToHexString(SHA256.HashData(bytes));
                    _recoveryOnly = true;
                    RestoreCore(new(_journal.TransactionId, _journal.CaptureEndpoint));
                }
                finally
                {
                    if (_journal is null) { _ownership?.Dispose(); _ownership = null; }
                }
            }, CancellationToken.None).ConfigureAwait(false);
        }
        finally { _serial.Release(); }
    }

    private RoutingJournal RequireOwned(RoutingLease lease)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_ownership is null || _journal is null || _journal.TransactionId != lease.TransactionId ||
            !StringComparer.Ordinal.Equals(_journal.CaptureEndpoint, lease.CaptureEndpointId) ||
            Convert.ToHexString(SHA256.HashData(ReadJournalBytes())) != _journalHash)
            throw new RoomFlowException(ErrorCode.RestoreFailed, "Audio routing ownership changed. No saved routing will be overwritten.");
        return _journal;
    }

    private byte[] ReadJournalBytes()
    {
        RejectReparseFile(JournalPath);
        using var stream = new FileStream(JournalPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is <= 0 or > 16384) throw new InvalidDataException("Invalid routing journal size.");
        byte[] bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private void AcquireOwnership()
    {
        string directory = Path.GetFullPath(journalDirectory);
        if (!Path.IsPathFullyQualified(journalDirectory) || directory.StartsWith(@"\\", StringComparison.Ordinal))
            throw new InvalidDataException("Routing state must use a local directory.");
        for (string? part = directory; part is not null; part = Path.GetDirectoryName(part))
            if (Directory.Exists(part) && (File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Routing state cannot use a reparse point.");
        Directory.CreateDirectory(directory);
        RejectReparseFile(JournalPath);
        RejectReparseFile(Path.Combine(directory, "routing-v1.owner"));
        _ownership = new FileStream(Path.Combine(directory, "routing-v1.owner"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private static void RejectReparseFile(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                throw new InvalidDataException("Routing state must use an ordinary local file.");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }

    public async ValueTask DisposeAsync()
    {
        await _serial.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (_disposed) return;
            try
            {
                if (_journal is not null)
                    await Task.Run(() => RestoreCore(new(_journal.TransactionId, _journal.CaptureEndpoint))).ConfigureAwait(false);
            }
            finally
            {
                // A failed restore leaves its durable journal for the guardian/next explicit recovery.
                _ownership?.Dispose();
                _ownership = null;
                _disposed = true;
            }
        }
        finally { _serial.Release(); }
    }

    public static bool IsVirtualOutput(WindowsOutputEndpoint endpoint) => new[]
    {
        "cable input", "voicemeeter input", "voicemeeter aux input", "virtual audio cable", "virtual cable"
    }.Any(pattern => endpoint.Name.Contains(pattern, StringComparison.OrdinalIgnoreCase));

    private static void Validate(RoutingJournal journal)
    {
        if (journal.Schema != 1 || journal.TransactionId == Guid.Empty || string.IsNullOrWhiteSpace(journal.CaptureEndpoint) ||
            journal.CaptureEndpoint.Length > 1024 || journal.Roles is null || journal.Roles.Length != 3 ||
            journal.Roles.Select(r => r.Role).Distinct().Count() != 3 || journal.Roles.Any(r => !Enum.IsDefined(r.Role) ||
                string.IsNullOrWhiteSpace(r.PreviousEndpoint) || r.PreviousEndpoint.Length > 1024))
            throw new InvalidDataException("Invalid routing journal.");
    }

    private static void RejectDuplicateMembers(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Array) foreach (var item in value.EnumerateArray()) RejectDuplicateMembers(item);
        if (value.ValueKind != JsonValueKind.Object) return;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in value.EnumerateObject())
        {
            if (!names.Add(property.Name)) throw new InvalidDataException("Duplicate routing journal member.");
            RejectDuplicateMembers(property.Value);
        }
    }
}
