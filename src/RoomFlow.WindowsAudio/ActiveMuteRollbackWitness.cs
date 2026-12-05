using System.Threading.Channels;
using RoomFlow.Core;

namespace RoomFlow.WindowsAudio;

// UI-owned observation starts before Prepare and survives sibling guardian
// death. This is not a persisted token and cannot be recreated at next start.
public sealed class ActiveMuteRollbackWitness : IAsyncDisposable
{
    private readonly IWindowsEndpointMute _endpoints;
    private readonly Dictionary<string, Observation> _outputs = new(StringComparer.Ordinal);
    private readonly Channel<Change> _changes = Channel.CreateBounded<Change>(new BoundedChannelOptions(1024)
    { SingleReader = true, SingleWriter = false, FullMode = BoundedChannelFullMode.Wait });
    private readonly object _gate = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _monitor;
    private RoutingLease? _lease;
    private IGuardianLifetime? _guardian;
    private int _lost;
    private bool _disposed;

    public ActiveMuteRollbackWitness(IWindowsEndpointMute endpoints)
    {
        _endpoints = endpoints;
        _endpoints.Changed += Changed;
        try
        {
            foreach (string id in Inventory()) _outputs.Add(id, new(_endpoints.GetMute(id)));
            if (!Inventory().SequenceEqual(_outputs.Keys.Order(StringComparer.Ordinal), StringComparer.Ordinal))
                throw Uncertain();
            Drain();
            if (_lost != 0 || _outputs.Values.Any(output => output.Relinquished)) throw Uncertain();
            _monitor = MonitorAsync();
        }
        catch { _endpoints.Changed -= Changed; _endpoints.Dispose(); _stop.Dispose(); throw; }
    }

    public void Arm(RoutingLease lease, IGuardianLifetime originalGuardian)
    {
        ArgumentNullException.ThrowIfNull(originalGuardian);
        lock (_gate)
        {
            CheckObserved();
            if (_lease is not null || lease.TransactionId == Guid.Empty ||
                lease.CaptureEndpointId != WindowsEndpointMuteRouting.CaptureEndpoint || originalGuardian.Ended.IsCompleted)
                throw Uncertain();
            foreach (var (id, output) in _outputs)
                if (_endpoints.GetMute(id) != output.PreviousMute) throw Uncertain();
            Drain();
            if (Volatile.Read(ref _lost) != 0 || _outputs.Values.Any(output => output.Relinquished) || originalGuardian.Ended.IsCompleted) throw Uncertain();
            _lease = lease;
            _guardian = originalGuardian;
        }
    }

    internal void Validate(RoutingLease lease, EndpointMuteJournal journal)
    {
        lock (_gate)
        {
            CheckObserved();
            if (_lease != lease || _guardian is null || !_guardian.Ended.IsCompletedSuccessfully ||
                journal.Transaction != lease.TransactionId || journal.Outputs.Length != _outputs.Count)
                throw Uncertain();
            foreach (var output in journal.Outputs)
                if (!_outputs.TryGetValue(output.Endpoint, out var observed) || observed.PreviousMute != output.PreviousMute)
                    throw Uncertain();
        }
    }

    internal bool Relinquished(string endpoint)
    {
        lock (_gate)
        {
            CheckObserved();
            return !_outputs.TryGetValue(endpoint, out var output) || output.Relinquished;
        }
    }

    internal bool CanRestore(string endpoint)
    {
        lock (_gate)
        {
            CheckObserved();
            return _guardian?.Ended.IsCompletedSuccessfully == true && _outputs.TryGetValue(endpoint, out var output) &&
                !output.PreviousMute && output.OwnMuteSeen && !output.Relinquished && output.LastMute;
        }
    }

    private void Changed(string endpoint, bool muted, Guid context)
    {
        // No COM, file IO, waits or caller code on the Windows callback thread.
        if (!_changes.Writer.TryWrite(new(endpoint, muted, context))) Interlocked.Exchange(ref _lost, 1);
    }

    private void Drain()
    {
        while (_changes.Reader.TryRead(out var change))
        {
            if (!_outputs.TryGetValue(change.Endpoint, out var output)) { Interlocked.Exchange(ref _lost, 1); continue; }
            if (_lease is not null && change.Context == _lease.TransactionId)
            {
                if (change.Muted && !output.PreviousMute) output.OwnMuteSeen = true;
            }
            else if (change.Muted != output.LastMute) output.Relinquished = true;
            output.LastMute = change.Muted;
        }
    }

    private void CheckObserved(string[]? inventory = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Drain();
        if (Volatile.Read(ref _lost) != 0 ||
            !(inventory ?? Inventory()).SequenceEqual(_outputs.Keys.Order(StringComparer.Ordinal), StringComparer.Ordinal)) throw Uncertain();
    }

    private string[] Inventory()
    {
        string[] ids = _endpoints.ListActiveOutputs().Order(StringComparer.Ordinal).ToArray();
        if (ids.Length is < 1 or > 256 || ids.Any(id => string.IsNullOrWhiteSpace(id) || id.Length > 1024 || id.Contains('\0')) ||
            ids.Distinct(StringComparer.Ordinal).Count() != ids.Length) throw Uncertain();
        return ids;
    }

    private async Task MonitorAsync()
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
            while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false))
            {
                // Slow OS enumeration must not hold the witness state lock.
                string[] inventory = Inventory();
                lock (_gate) CheckObserved(inventory);
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch { Interlocked.Exchange(ref _lost, 1); }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            Interlocked.Exchange(ref _lost, 1);
            _endpoints.Changed -= Changed;
        }
        await _stop.CancelAsync().ConfigureAwait(false);
        await _monitor.ConfigureAwait(false);
        _endpoints.Dispose();
        _stop.Dispose();
    }

    private static RoomFlowException Uncertain() => new(ErrorCode.RestoreFailed,
        "The original audio change could not be observed continuously. The restoration journal was retained.");
    private sealed class Observation(bool previousMute)
    {
        public bool PreviousMute { get; } = previousMute;
        public bool LastMute = previousMute;
        public bool OwnMuteSeen;
        public bool Relinquished;
    }
    private sealed record Change(string Endpoint, bool Muted, Guid Context);
}
