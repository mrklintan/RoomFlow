using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using RoomFlow.Core;

namespace RoomFlow.WindowsAudio;

public sealed record EndpointMuteSnapshot(string Endpoint, bool PreviousMute, bool Intent, bool Relinquished);
public sealed record EndpointMuteJournal(int Schema, Guid Transaction, EndpointMuteSnapshot[] Outputs);

// No default endpoint changes or driver installation. An alive session guardian
// retains notifications and restoration ownership across UI/engine failure.
public sealed class WindowsEndpointMuteRouting(IWindowsEndpointMute endpoints, string journalDirectory)
    : IAudioRouting, IAudioRoutingLifetime, IAsyncDisposable
{
    public const string CaptureEndpoint = "roomflow:process-loopback";
    private readonly SemaphoreSlim _serial = new(1, 1);
    private readonly ConcurrentDictionary<string, byte> _external = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource _failure = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static readonly JsonSerializerOptions Json = new()
    {
        MaxDepth = 6, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true
    };
    private EndpointMuteJournal? _journal;
    private string? _journalHash;
    private FileStream? _owner;
    private Task? _monitor;
    private bool _subscribed;
    private bool _disposed;
    public Task Failure => _failure.Task;
    private string JournalPath => Path.Combine(journalDirectory, "endpoint-mute-v1.json");

    public async Task<RoutingLease> PrepareAsync(CancellationToken cancellationToken)
    {
        RoutingLease? result = null;
        await SerialAsync(() =>
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_journal is not null || _failure.Task.IsCompleted)
                throw RoutingError("Create a new routing owner before starting another session.");
            Acquire();
            try
            {
                if (File.Exists(JournalPath) || File.Exists(Path.Combine(journalDirectory, "routing-v1.json")))
                    throw RoutingError("A previous audio change needs restoration before playback.");
                _external.Clear();
                endpoints.Changed += OnChanged;
                _subscribed = true;
                // Publish the transaction before subscriptions can deliver events.
                _journal = new(1, Guid.NewGuid(), []);
                var inventory = Inventory();
                RequireHardwareCoverage(inventory);
                var outputs = inventory.Select(id => new EndpointMuteSnapshot(id, endpoints.GetMute(id), false, false)).ToArray();
                cancellationToken.ThrowIfCancellationRequested();
                _journal = _journal with { Outputs = outputs };
                Save(create: true);
                result = new(_journal.Transaction, CaptureEndpoint);
            }
            catch
            {
                _journal = null;
                Unsubscribe();
                Release();
                throw;
            }
        }, cancellationToken).ConfigureAwait(false);
        return result!;
    }

    public Task CommitAsync(RoutingLease lease, CancellationToken cancellationToken) => SerialAsync(() =>
    {
        RequireOwned(lease);
        CheckCoverage();
        for (int index = 0; index < _journal!.Outputs.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var output = _journal.Outputs[index];
            if (_external.ContainsKey(output.Endpoint) || endpoints.GetMute(output.Endpoint) != output.PreviousMute)
                throw RoutingError("Windows audio changed while playback was preparing.");
            if (output.PreviousMute) continue;
            // The write-ahead intent also covers a setter that changes Windows then throws.
            _journal.Outputs[index] = output with { Intent = true };
            Save();
            if (_external.ContainsKey(output.Endpoint)) throw RoutingError("Windows audio ownership changed.");
            endpoints.SetMute(output.Endpoint, true, _journal.Transaction);
            if (!endpoints.GetMute(output.Endpoint) || _external.ContainsKey(output.Endpoint))
                throw RoutingError("Windows did not confirm local audio silence.");
        }
        CheckCoverage();
        _monitor ??= MonitorAsync();
    }, cancellationToken);

    public Task RestoreAsync(RoutingLease lease, CancellationToken cancellationToken) => SerialAsync(() =>
    {
        if (_journal is not null) RestoreCore(lease, recovery: false);
    }, CancellationToken.None);

    public Task RecoverAsync(CancellationToken cancellationToken) => SerialAsync(() =>
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_journal is not null) throw RoutingError("Stop the active audio session before recovering audio.");
        Acquire();
        try
        {
            if (!File.Exists(JournalPath)) return;
            byte[] bytes = ReadJournal();
            using var document = JsonDocument.Parse(bytes);
            RejectDuplicates(document.RootElement);
            var journal = JsonSerializer.Deserialize<EndpointMuteJournal>(bytes, Json)
                ?? throw new InvalidDataException("Invalid endpoint mute journal.");
            Validate(journal);
            _journal = journal;
            _journalHash = Convert.ToHexString(SHA256.HashData(bytes));
            RestoreCore(new(journal.Transaction, CaptureEndpoint), recovery: true);
        }
        finally
        {
            // After complete guardian loss, a still-muted endpoint cannot establish
            // whether a later user chose mute. Keep the journal; never guess ownership.
            _journal = null;
            _journalHash = null;
            Release();
        }
    }, cancellationToken);

    // Only a still-alive UI witness armed before Commit can bridge loss of the
    // exact original guardian. Its successful retained lifetime, exclusive owner
    // lock and original journal all have to agree before conditional rollback.
    public Task RestoreWithWitnessAsync(RoutingLease lease, ActiveMuteRollbackWitness witness, CancellationToken cancellationToken) => SerialAsync(() =>
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_journal is not null) throw RoutingError("Stop the active routing owner before witnessed restoration.");
        Acquire();
        try
        {
            byte[] bytes = ReadJournal();
            using var document = JsonDocument.Parse(bytes);
            RejectDuplicates(document.RootElement);
            var journal = JsonSerializer.Deserialize<EndpointMuteJournal>(bytes, Json)
                ?? throw new InvalidDataException("Invalid endpoint mute journal.");
            Validate(journal);
            witness.Validate(lease, journal);
            _journal = journal;
            _journalHash = Convert.ToHexString(SHA256.HashData(bytes));
            bool changed = false;
            for (int index = 0; index < journal.Outputs.Length; index++)
            {
                var output = journal.Outputs[index];
                if (!output.Relinquished && witness.Relinquished(output.Endpoint))
                {
                    journal.Outputs[index] = output with { Relinquished = true };
                    changed = true;
                }
            }
            if (changed) Save();
            RestoreCore(lease, recovery: true, witness);
        }
        finally { _journal = null; _journalHash = null; Release(); }
    }, cancellationToken);

    private void RestoreCore(RoutingLease lease, bool recovery, ActiveMuteRollbackWitness? witness = null)
    {
        RequireOwned(lease);
        PersistExternalChanges();
        List<Exception> failures = [];
        foreach (var output in _journal!.Outputs)
        {
            if (!output.Intent || output.PreviousMute || output.Relinquished || _external.ContainsKey(output.Endpoint)) continue;
            try
            {
                if (witness?.Relinquished(output.Endpoint) == true) continue;
                if (!endpoints.GetMute(output.Endpoint)) continue;
                if (recovery && witness is null) throw RoutingError("Audio mute ownership is uncertain after guardian loss. Restore this output in Windows audio settings.");
                if (witness is not null && !witness.CanRestore(output.Endpoint))
                {
                    if (witness.Relinquished(output.Endpoint)) continue;
                    throw RoutingError("The UI did not observe this original mute change. Restore this output in Windows audio settings.");
                }
                if (_external.ContainsKey(output.Endpoint)) continue;
                endpoints.SetMute(output.Endpoint, false, _journal.Transaction);
                if (endpoints.GetMute(output.Endpoint)) throw RoutingError("Windows did not confirm audio restoration.");
            }
            catch (Exception error) { failures.Add(error); }
        }
        if (failures.Count != 0) throw new RoomFlowException(ErrorCode.RestoreFailed,
            "Local audio could not be restored completely. The saved restoration state was retained.");
        witness?.Validate(lease, _journal!);
        RequireOwned(lease);
        File.Delete(JournalPath);
        _journal = null;
        _journalHash = null;
        Unsubscribe();
        Release();
    }

    private async Task MonitorAsync()
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
            while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false))
            {
                await SerialAsync(() =>
                {
                    if (_journal is null) return;
                    RequireOwned(new(_journal.Transaction, CaptureEndpoint));
                    PersistExternalChanges();
                    CheckCoverage();
                    if (_external.Count != 0 || _journal.Outputs.Any(output => !endpoints.GetMute(output.Endpoint)))
                        throw RoutingError("Local audio silence changed. Playback was stopped.");
                }, _stop.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch { _failure.TrySetException(RoutingError("Audio routing coverage or ownership changed. Playback must stop.")); }
    }

    private void OnChanged(string endpoint, bool muted, Guid context)
    {
        var journal = _journal;
        if (journal is null || context == journal.Transaction) return;
        var output = journal.Outputs.FirstOrDefault(output => output.Endpoint == endpoint);
        // Volume-only notifications with unchanged mute do not transfer mute ownership.
        if (output is null || muted != (output.Intent || output.PreviousMute)) _external.TryAdd(endpoint, 0);
    }

    private void PersistExternalChanges()
    {
        bool changed = false;
        for (int index = 0; index < _journal!.Outputs.Length; index++)
        {
            var output = _journal.Outputs[index];
            if (!output.Relinquished && _external.ContainsKey(output.Endpoint))
            {
                _journal.Outputs[index] = output with { Relinquished = true };
                changed = true;
            }
        }
        if (changed) Save();
    }

    private string[] Inventory()
    {
        var ids = endpoints.ListActiveOutputs().Order(StringComparer.Ordinal).ToArray();
        if (ids.Length is < 1 or > 256 || ids.Any(id => string.IsNullOrWhiteSpace(id) || id.Length > 1024 || id.Contains('\0')) ||
            ids.Distinct(StringComparer.Ordinal).Count() != ids.Length) throw RoutingError("Invalid active audio output inventory.");
        return ids;
    }

    private void CheckCoverage()
    {
        var inventory = Inventory();
        RequireHardwareCoverage(inventory);
        if (!inventory.SequenceEqual(_journal!.Outputs.Select(output => output.Endpoint).Order(StringComparer.Ordinal), StringComparer.Ordinal))
            throw RoutingError("The active audio output inventory changed. Start playback again after checking Windows audio.");
    }

    private void RequireHardwareCoverage(IEnumerable<string> inventory)
    {
        if (inventory.Any(endpoint => !endpoints.SupportsHardwareMute(endpoint)))
            throw RoutingError("This Windows output cannot guarantee hardware mute for all system audio. Select a hardware-mute-capable output before starting.");
    }

    private void RequireOwned(RoutingLease lease)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_owner is null || _journal is null || lease.TransactionId != _journal.Transaction || lease.CaptureEndpointId != CaptureEndpoint ||
            Convert.ToHexString(SHA256.HashData(ReadJournal())) != _journalHash)
            throw new RoomFlowException(ErrorCode.RestoreFailed, "The audio restoration state changed. No saved settings were overwritten.");
    }

    private async Task SerialAsync(Action action, CancellationToken cancellationToken)
    {
        await _serial.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { await Task.Run(action, CancellationToken.None).ConfigureAwait(false); }
        finally { _serial.Release(); }
    }

    private void Acquire()
    {
        if (_owner is not null) throw RoutingError("Audio routing is already owned.");
        string directory = Path.GetFullPath(journalDirectory);
        if (!Path.IsPathFullyQualified(journalDirectory) || directory.StartsWith(@"\\", StringComparison.Ordinal))
            throw new InvalidDataException("Audio restoration state must use a local directory.");
        SafePath(directory);
        Directory.CreateDirectory(directory);
        SafePath(directory);
        string ownerPath = Path.Combine(directory, "routing-v1.owner");
        SafePath(ownerPath);
        var owner = new FileStream(ownerPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try { SafePath(ownerPath); _owner = owner; }
        catch { owner.Dispose(); throw; }
    }

    private byte[] ReadJournal()
    {
        SafePath(JournalPath);
        using var stream = new FileStream(JournalPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is <= 0 or > 1048576) throw new InvalidDataException("Invalid audio restoration state size.");
        byte[] bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private void Save(bool create = false)
    {
        Validate(_journal!);
        if (!create && Convert.ToHexString(SHA256.HashData(ReadJournal())) != _journalHash)
            throw new InvalidDataException("Audio restoration state ownership changed.");
        SafePath(JournalPath);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(_journal, Json);
        string temporary = JournalPath + "." + Guid.NewGuid().ToString("N") + ".writing";
        using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        { stream.Write(bytes); stream.Flush(true); }
        File.Move(temporary, JournalPath, !create);
        _journalHash = Convert.ToHexString(SHA256.HashData(bytes));
    }

    private static void Validate(EndpointMuteJournal journal)
    {
        if (journal.Schema != 1 || journal.Transaction == Guid.Empty || journal.Outputs is null || journal.Outputs.Length is < 1 or > 256 ||
            journal.Outputs.Any(output => output is null || string.IsNullOrWhiteSpace(output.Endpoint) || output.Endpoint.Length > 1024 ||
                output.Endpoint.Contains('\0') || output.PreviousMute && output.Intent) ||
            journal.Outputs.Select(output => output.Endpoint).Distinct(StringComparer.Ordinal).Count() != journal.Outputs.Length)
            throw new InvalidDataException("Invalid audio restoration state.");
    }

    private static void SafePath(string path)
    {
        for (string? part = path; part is not null; part = Path.GetDirectoryName(part))
        {
            try { if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("Audio state cannot use reparse points."); }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    private static void RejectDuplicates(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array) foreach (var child in element.EnumerateArray()) RejectDuplicates(child);
        if (element.ValueKind != JsonValueKind.Object) return;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in element.EnumerateObject())
        { if (!names.Add(property.Name)) throw new InvalidDataException("Duplicate audio restoration field."); RejectDuplicates(property.Value); }
    }

    private void Release() { _owner?.Dispose(); _owner = null; }
    private void Unsubscribe() { if (_subscribed) endpoints.Changed -= OnChanged; _subscribed = false; }
    private static RoomFlowException RoutingError(string message) => new(ErrorCode.RoutingFailed, message);

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        if (_monitor is not null) await _monitor.ConfigureAwait(false);
        await SerialAsync(() =>
        {
            if (_disposed) return;
            try { if (_journal is not null) RestoreCore(new(_journal.Transaction, CaptureEndpoint), recovery: false); }
            finally { Unsubscribe(); Release(); _disposed = true; endpoints.Dispose(); }
        }, CancellationToken.None).ConfigureAwait(false);
    }
}
