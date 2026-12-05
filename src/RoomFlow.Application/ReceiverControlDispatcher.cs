using RoomFlow.Core;

namespace RoomFlow.Application;

public sealed record ReceiverControlRequest(long Generation, long Revision, ReceiverId Receiver, VolumeState Volume, ReceiverDelay Delay);
public sealed record ReceiverControlResult(ReceiverControlRequest Request, int? ConfirmedVolume, DelayState? Delay, SessionError? Error = null);

// One latest request per logical receiver, one worker per receiver/generation.
// A cancelled old sender cannot own the new generation's queue or publish stale UI state.
public sealed class ReceiverControlDispatcher(
    Func<ReceiverControlRequest, CancellationToken, Task<ReceiverControlResult>> send,
    Func<ReceiverControlResult, CancellationToken, Task> publish) : IAsyncDisposable
{
    private sealed class Worker(long generation, CancellationToken token)
    {
        internal readonly long Generation = generation;
        internal readonly CancellationToken Token = token;
        internal ReceiverControlRequest? Latest;
        internal bool Running;
        internal long RunId;
        internal CancellationTokenSource? Current;
    }
    private readonly object _sync = new();
    private readonly Dictionary<ReceiverId, Worker> _workers = [];
    private readonly HashSet<Task> _running = [];
    private CancellationTokenSource _generationStop = new();
    private long _generation, _revision;
    private bool _active, _disposed;

    public bool IsCurrent(long generation) { lock (_sync) return _active && generation == _generation; }

    public Task BeginSessionAsync() => ChangeSessionAsync(true);

    public void Submit(ReceiverId receiver, VolumeState volume, ReceiverDelay delay)
    {
        ArgumentNullException.ThrowIfNull(receiver);
        ArgumentNullException.ThrowIfNull(volume);
        ArgumentNullException.ThrowIfNull(delay);
        lock (_sync)
        {
            if (!_active || _disposed) return;
            if (!_workers.TryGetValue(receiver, out var worker) || worker.Generation != _generation)
            {
                if (_workers.Count >= 512) throw new InvalidOperationException("The receiver control capacity is exhausted.");
                worker = new(_generation, _generationStop.Token);
                _workers[receiver] = worker;
            }
            worker.Latest = new(_generation, ++_revision, receiver, volume, delay);
            // Supersede the current transition, without cancelling the audio
            // session generation. Adapters cancel only that delay token.
            if (worker.Current is not null) _ = worker.Current.CancelAsync();
            if (worker.Running) return;
            StartWorker(worker);
        }
    }

    private void StartWorker(Worker worker)
    {
        worker.Running = true;
        var task = RunAsync(worker, ++worker.RunId);
        _running.Add(task);
        _ = task.ContinueWith(completed => { _ = completed.Exception; lock (_sync) _running.Remove(completed); },
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private async Task RunAsync(Worker worker, long runId)
    {
        await Task.Yield(); // Publish worker/task ownership before any synchronous callback completes.
        try
        {
            while (true)
            {
                ReceiverControlRequest request;
                using var current = CancellationTokenSource.CreateLinkedTokenSource(worker.Token);
                lock (_sync)
                {
                    if (!_active || worker.Generation != _generation || worker.Token.IsCancellationRequested || worker.Latest is null)
                    {
                        worker.Running = false;
                        return;
                    }
                    request = worker.Latest;
                    worker.Latest = null;
                    worker.Current = current;
                }
                ReceiverControlResult result;
                try
                {
                    result = await send(request, current.Token).WaitAsync(worker.Token).ConfigureAwait(false);
                    if (result.Request != request) throw new RoomFlowException(ErrorCode.SessionFailed, "The receiver control response belongs to another request.");
                }
                catch (OperationCanceledException) when (worker.Token.IsCancellationRequested) { return; }
                catch (OperationCanceledException) when (current.IsCancellationRequested) { lock (_sync) { if (ReferenceEquals(worker.Current, current)) worker.Current = null; } continue; }
                catch (RoomFlowException error) { result = new(request, null, null, new(error.Code, error.Message)); }
                catch (Exception) { result = new(request, null, null, new(ErrorCode.SessionFailed, "The receiver control was not confirmed.")); }
                lock (_sync) { if (ReferenceEquals(worker.Current, current)) worker.Current = null; }
                if (!IsCurrent(worker.Generation) || worker.Token.IsCancellationRequested) return;
                if (current.IsCancellationRequested) continue;
                await publish(result, worker.Token).WaitAsync(worker.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (worker.Token.IsCancellationRequested) { }
        finally
        {
            lock (_sync)
            {
                if (worker.RunId == runId)
                {
                    worker.Running = false;
                    if (_active && worker.Generation == _generation && !worker.Token.IsCancellationRequested && worker.Latest is not null)
                        StartWorker(worker);
                }
            }
        }
    }

    public Task EndSessionAsync() => ChangeSessionAsync(false);

    private async Task ChangeSessionAsync(bool active, bool disposing = false)
    {
        CancellationTokenSource previous;
        Task[] running;
        lock (_sync)
        {
            if (_disposed && !disposing)
            {
                if (active) throw new ObjectDisposedException(nameof(ReceiverControlDispatcher));
                return;
            }
            _active = active;
            _generation++;
            previous = _generationStop;
            _generationStop = new();
            _workers.Clear();
            running = _running.ToArray();
        }
        try
        {
            try { await previous.CancelAsync().ConfigureAwait(false); }
            catch (Exception) { } // A control callback cannot suppress required session cleanup.
            try { await Task.WhenAll(running).ConfigureAwait(false); }
            catch (Exception) { } // A failed UI publisher cannot block Stop/Close.
        }
        finally { previous.Dispose(); }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_sync) { if (_disposed) return; _disposed = true; }
        await ChangeSessionAsync(false, true).ConfigureAwait(false);
        _generationStop.Dispose();
    }
}
