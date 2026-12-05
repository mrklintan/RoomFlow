using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using RoomFlow.AirPlay.Runtime;
using RoomFlow.Application;
using RoomFlow.Core;
using RoomFlow.WindowsAudio;

namespace RoomFlow.App;

public sealed class NativeSessionPipelineFactory(IReceiverCatalog catalog, IReceiverAuthorization? authorization = null) : ISessionPipelineFactory
{
    public ISessionPipeline Create() => CreateFor(catalog);
    public ISessionPipeline Create(SessionRequest request) =>
        CreateFor(request.Targets ?? new SessionReceiverCatalog(catalog, request.Receivers.Select(room => room.Id)));

    private ISessionPipeline CreateFor(IReceiverCatalog targets)
    {
        string state = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RoomFlow");
        var credentials = new WindowsCredentialStore(Path.Combine(state, "credentials"), new DpapiUserSecretProtector());
        var host = new NativeAudioHost(targets, credentials, AppContext.BaseDirectory, authorization);
        var routing = new GuardedRoutingSession(host);
        return new AudioSessionPipeline(host, host, routing, targets);
    }
}

// UI-side owner. The helper is a sibling of the engine and does not inherit its
// kill-on-close Job handle. Only retained query/synchronize process copies cross.
public sealed class GuardedRoutingSession : IAudioRouting, IAudioRoutingLifetime, IAsyncDisposable
{
    private readonly SemaphoreSlim _serial = new(1);
    private readonly object _ownershipGate = new();
    private readonly IGuardedRoutingPlatform _platform;
    private readonly CancellationTokenSource _preparationStop = new();
    private readonly TimeSpan _pendingWait;
    private Task<IGuardedRoutingWitness>? _witnessCreation;
    private Task? _guardianCreation, _arming, _witnessDisposal;
    private Task<IAudioRouting>? _connection;
    private Task<RoutingLease>? _prepareRequest;
    private Task? _commitRequest, _lateCleanup;
    private bool _prepareAttempted;
    private int _cleanupRequested;
    public GuardedRoutingSession(NativeAudioHost host, string? guardianExecutable = null)
        : this(new NativeGuardedRoutingPlatform(host, guardianExecutable), TimeSpan.FromSeconds(2)) { }
    internal GuardedRoutingSession(IGuardedRoutingPlatform platform, TimeSpan pendingWait)
    { _platform = platform; _pendingWait = pendingWait; }
    private bool CallsPending => _witnessCreation is { IsCompleted: false } || _guardianCreation is { IsCompleted: false } ||
        _arming is { IsCompleted: false } || _connection is { IsCompleted: false } || _witnessDisposal is { IsCompleted: false } || _prepareRequest is { IsCompleted: false } || _commitRequest is { IsCompleted: false } || _guardian?.CreationPending == true;
    public bool PreparationPending => CallsPending || _lateCleanup is { IsCompleted: false };
    private readonly TaskCompletionSource _failure = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private IGuardedRoutingProcess? _guardian;
    private IGuardianLifetime? _lifetime;
    private IAudioRouting? _client;
    private RoutingLease? _lease;
    private Task? _watch;
    private IGuardedRoutingWitness? _witness;
    private bool _witnessArmed;
    private volatile bool _restoring;
    private bool _restored, _disposed;
    public Task Failure => _failure.Task;
    // Original/cached observations only. False Exited means unconfirmed; it is
    // not a PID lookup or a positive assertion that the process is still alive.
    public OriginalGuardianObservation GuardianObservation
    {
        get
        {
            if (_guardian is null) return new(false, 0, 0, false, null);
            return _guardian.Observation;
        }
    }

    public async Task<RoutingLease> PrepareAsync(CancellationToken cancellationToken)
    {
        using var preparation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _preparationStop.Token);
        CancellationToken token = preparation.Token;
        await _serial.WaitAsync(token).ConfigureAwait(false);
        var stage=PreparationStage.HostLaunch;
        try
        {
            CheckPreparing(token);
            if (_prepareAttempted) throw new InvalidOperationException("The routing helper is single use.");
            _prepareAttempted = true;
            await _platform.EnsureHostAsync(token).WaitAsync(token).ConfigureAwait(false);
            CheckPreparing(token);
            // Scheduling tokens cannot cancel a started synchronous OS/RPC call.
            // Retain the actual tasks and cancel only the caller's wait.
            stage=PreparationStage.MuteWitness;
            _witnessCreation = Task.Run(_platform.CreateWitness);
            _witness = await _witnessCreation.WaitAsync(token).ConfigureAwait(false);
            CheckPreparing(token);
            stage=PreparationStage.GuardianLaunch;
            _guardian = _platform.CreateGuardian(); // Publish original owner BEFORE Start.
            _guardianCreation = Task.Run(_guardian.Start);
            await _guardianCreation.WaitAsync(token).ConfigureAwait(false);
            CheckPreparing(token);
            stage=PreparationStage.GuardianHandshake;
            _lifetime = _guardian.RetainLifetime();
            _connection = _platform.ConnectAsync(_guardian, _lifetime, token);
            _client = await _connection.WaitAsync(token).ConfigureAwait(false);
            CheckPreparing(token);
            _watch = WatchAsync();
            stage=PreparationStage.GuardianReservation;
            lock (_ownershipGate)
            {
                CheckPreparing(token);
                _guardian.MarkRoutingOwnershipPossible();
                _prepareRequest = _client.PrepareAsync(token);
            }
            _lease = await _prepareRequest.WaitAsync(token).ConfigureAwait(false);
            return _lease;
        }
        catch(Exception error) when(error is not OperationCanceledException || !token.IsCancellationRequested){throw PreparationFailures.Wrap(error,stage,ErrorCode.RoutingFailed);}
        finally { _serial.Release(); }
    }
    public async Task CommitAsync(RoutingLease lease, CancellationToken cancellationToken)
    {
        using var preparation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _preparationStop.Token);
        CancellationToken token = preparation.Token;
        await _serial.WaitAsync(token).ConfigureAwait(false);
        var stage=PreparationStage.MuteWitness;
        try
        {
            CheckPreparing(token); RequireLease(lease);
            if (!_witnessArmed)
            {
                _arming = Task.Run(() => _witness!.Arm(lease, _lifetime!));
                await _arming.WaitAsync(token).ConfigureAwait(false);
                CheckPreparing(token); _witnessArmed = true;
            }
            stage=PreparationStage.RoutingCommit;
            lock (_ownershipGate)
            {
                CheckPreparing(token);
                _commitRequest = _client!.CommitAsync(lease, token);
            }
            await _commitRequest.WaitAsync(token).ConfigureAwait(false);
        }
        catch(Exception error) when(error is not OperationCanceledException || !token.IsCancellationRequested){throw PreparationFailures.Wrap(error,stage,ErrorCode.RoutingFailed);}
        finally { _serial.Release(); }
    }
    private void CheckPreparing(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed || Volatile.Read(ref _cleanupRequested) != 0, this);
    }
    public async Task RestoreAsync(RoutingLease lease, CancellationToken cancellationToken)
    {
        await _serial.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (_restored) return;
            RequireLease(lease); _restoring = true;
            try { await _client!.RestoreAsync(lease, CancellationToken.None).ConfigureAwait(false); }
            catch (Exception error) when (error is IOException or ObjectDisposedException or RoomFlowException)
            {
                // Engine death also tells this exact guardian to restore. Its
                // normal exit is usable only after the original retained handle
                // signals and source-defined helper cleanup succeeded with code0.
                await RestoreAfterGuardianDeathAsync(lease).ConfigureAwait(false);
            }
            _lease = null; _restored = true;
        }
        finally { _serial.Release(); }
    }
    public Task RecoverAsync(CancellationToken cancellationToken) => Task.FromException(new RoomFlowException(ErrorCode.RestoreFailed,
        "Audio restoration needs the original routing guardian. Check Windows audio and the retained restoration journal."));
    private async Task WatchAsync()
    {
        try
        {
            await _lifetime!.Ended.ConfigureAwait(false);
            if (!_restoring && !_platform.HostStopping)
                _failure.TrySetException(new RoomFlowException(ErrorCode.RoutingFailed, "The audio routing guardian ended unexpectedly. Playback stopped."));
        }
        catch (Exception)
        {
            if (!_restoring && !_platform.HostStopping)
                _failure.TrySetException(new RoomFlowException(ErrorCode.RoutingFailed, "The audio routing guardian could no longer be observed. Playback stopped."));
        }
    }
    private async Task RestoreAfterGuardianDeathAsync(RoutingLease lease)
    {
        // No persistent rollback is attempted while the original engine might
        // still render remotely. Failed native reap remains pending and retries
        // retain the same observer/lease instead of guessing a new transaction.
        await _platform.StopHostAsync().ConfigureAwait(false);
        if (_guardian is null || _lifetime is null) throw new RoomFlowException(ErrorCode.RestoreFailed, "The original audio guardian is unavailable.");
        try { await _lifetime.Ended.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
        catch (TimeoutException) { throw new RoomFlowException(ErrorCode.RestoreFailed, "The original audio guardian has not completed restoration."); }
        if (!_guardian.Observation.Exited) throw new RoomFlowException(ErrorCode.RestoreFailed, "The original audio guardian exit is unknown.");
        if (_guardian.Observation.ExitCode == 0) return; // Source-defined successful original cleanup, not an implicit-job exit-code rule.
        if (_witness is null || !_witnessArmed) throw new RoomFlowException(ErrorCode.RestoreFailed, "No continuous UI observation exists for this original audio change.");
        await _witness.RestoreAsync(lease).ConfigureAwait(false);
    }
    private void RequireLease(RoutingLease lease)
    {
        if (_lease != lease || _client is null) throw new RoomFlowException(ErrorCode.RestoreFailed, "The audio routing transaction is not owned by this session.");
    }
    public async ValueTask DisposeAsync()
    {
        // Stop intent is published before acquiring the operation semaphore.
        // Late Start/constructor/Arm returns can never send Prepare or Commit.
        lock (_ownershipGate) Interlocked.Exchange(ref _cleanupRequested, 1);
        await _preparationStop.CancelAsync().ConfigureAwait(false);
        await _serial.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (_disposed) return;
            _restoring = true;
            List<Exception> failures = [];
            async Task Attempt(Func<Task> cleanup)
            { try { await cleanup().ConfigureAwait(false); } catch (Exception error) { failures.Add(error); } }
            // A late authenticated connection is retained too; it must be closed
            // before reaping the original helper or releasing observation state.
            if (_connection is not null)
                await Attempt(async () => { await SettleAsync(_connection).ConfigureAwait(false); if (_connection.IsCompletedSuccessfully) _client ??= _connection.Result; }).ConfigureAwait(false);
            if (_client is IAsyncDisposable client) await Attempt(() => client.DisposeAsync().AsTask()).ConfigureAwait(false);
            if (_guardian is not null) await Attempt(_guardian.StopAsync).ConfigureAwait(false);
            // StopAsync may have retained unknown creation. Do not equate the
            // process owner's early failure with settlement of its Start task.
            if (_prepareRequest is not null) await Attempt(() => SettleAsync(_prepareRequest)).ConfigureAwait(false);
            if (_commitRequest is not null) await Attempt(() => SettleAsync(_commitRequest)).ConfigureAwait(false);
            if (_guardianCreation is not null) await Attempt(() => SettleAsync(_guardianCreation)).ConfigureAwait(false);
            if (_watch is not null) await Attempt(() => SettleAsync(_watch)).ConfigureAwait(false);
            if (_arming is not null) await Attempt(() => SettleAsync(_arming)).ConfigureAwait(false);
            if (_witnessCreation is not null)
                await Attempt(async () => { await SettleAsync(_witnessCreation).ConfigureAwait(false); if (_witnessCreation.IsCompletedSuccessfully) _witness ??= _witnessCreation.Result; }).ConfigureAwait(false);
            // Never dispose an observer concurrently with its synchronous Arm.
            if (_witness is not null && _arming is not { IsCompleted: false })
            {
                _witnessDisposal ??= Task.Run(async () => await _witness.DisposeAsync().ConfigureAwait(false));
                await Attempt(() => SettleAsync(_witnessDisposal)).ConfigureAwait(false);
                if (_witnessDisposal.IsFaulted) failures.Add(new IOException("The original audio observation cleanup failed."));
            }
            if (failures.Count != 0 || CallsPending)
            {
                if (CallsPending) _lateCleanup ??= Task.Run(FinishLateCleanupAsync);
                throw new IOException("Original routing preparation or cleanup remains pending or unknown; retain this owner.", failures.FirstOrDefault());
            }
            (_lifetime as IDisposable)?.Dispose(); _disposed = true;
        }
        finally { _serial.Release(); }
    }
    private async Task FinishLateCleanupAsync()
    {
        // Retain late results until they can be disposed/reaped. This resumes
        // cleanup of the same original resources, never Prepare/Commit or a new
        // launch. Known settled failures are retained for an explicit Stop retry.
        for (int phase = 0; phase < 6; phase++)
        {
            Task?[] operations = [_witnessCreation, _guardianCreation, _arming, _connection, _prepareRequest, _commitRequest, _witnessDisposal];
            try { await Task.WhenAll(operations.Where(operation => operation is not null && !operation.IsCompleted).Cast<Task>()).ConfigureAwait(false); }
            catch { } // Each retained task is inspected by original-owner cleanup.
            try { await DisposeAsync().ConfigureAwait(false); return; }
            catch { if (!CallsPending) return; }
        }
    }
    private async Task SettleAsync(Task operation)
    {
        try { await operation.WaitAsync(_pendingWait).ConfigureAwait(false); }
        catch (TimeoutException) { throw new IOException("An original routing preparation call has not settled."); }
        catch { if (!operation.IsCompleted) throw; _ = operation.Exception; } // Known failed preparation owns no returned resource.
    }

    public static async Task<int> RunHelperAsync(string[] args)
    {
        if (args.Length != 4 || args[0] != "--routing-guardian-v1") return 2;
        try
        {
            using var uiHandle = Inherited(args[2]); using var engineHandle = Inherited(args[3]);
            using var ui = new RetainedProcessLifetime(uiHandle); using var engine = new RetainedProcessLifetime(engineHandle);
            using var endpoints = new WindowsEndpointMute();
            string state = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RoomFlow", "audio-restoration");
            await using var routing = new WindowsEndpointMuteRouting(endpoints, state);
            await GuardianPipe.RunHelperAsync(args[1], ui, engine, routing, CancellationToken.None).ConfigureAwait(false);
            return 0;
        }
        catch (Exception) { return 2; } // No endpoint IDs, OS error text or paths enter stdout/diagnostics.
    }
    private static SafeProcessHandle Inherited(string text)
    {
        if (!long.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out long value) || value == 0 || value == -1)
            throw new InvalidDataException("Invalid inherited process reference.");
        return new SafeProcessHandle((nint)value, true);
    }
}

public sealed record OriginalGuardianObservation(bool Created, uint ProcessId, long CreationFileTime, bool Exited, uint? ExitCode);

// Narrow platform boundaries let tests block the actual production composition
// without running CreateProcess, COM, audio or a second orchestration algorithm.
internal interface IGuardedRoutingPlatform
{
    bool HostStopping { get; }
    Task EnsureHostAsync(CancellationToken token);
    Task StopHostAsync();
    IGuardedRoutingWitness CreateWitness();
    IGuardedRoutingProcess CreateGuardian();
    Task<IAudioRouting> ConnectAsync(IGuardedRoutingProcess process, IGuardianLifetime lifetime, CancellationToken token);
}
internal interface IGuardedRoutingProcess
{
    void Start();
    bool CreationPending { get; }
    IGuardianLifetime RetainLifetime();
    void MarkRoutingOwnershipPossible();
    Task StopAsync();
    OriginalGuardianObservation Observation { get; }
}
internal interface IGuardedRoutingWitness : IAsyncDisposable
{
    void Arm(RoutingLease lease, IGuardianLifetime originalGuardian);
    Task RestoreAsync(RoutingLease lease);
}
internal sealed class NativeGuardedRoutingPlatform(NativeAudioHost host, string? executable) : IGuardedRoutingPlatform
{
    public bool HostStopping => host.Stopping;
    public async Task EnsureHostAsync(CancellationToken token) => _ = await host.EnsureStartedAsync(token).ConfigureAwait(false);
    public Task StopHostAsync() => host.StopAsync(CancellationToken.None);
    public IGuardedRoutingWitness CreateWitness() => new NativeRoutingWitness(new ActiveMuteRollbackWitness(new WindowsEndpointMute()));
    public IGuardedRoutingProcess CreateGuardian()
    {
        string path = executable ?? Environment.ProcessPath ?? throw new IOException("The app executable is unavailable.");
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) || !Path.GetFileName(path).Equals("RoomFlow.App.exe", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Use the complete RoomFlow app package for playback.");
        string hash; using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) hash = Convert.ToHexString(SHA256.HashData(file));
        string pipe = GuardianPipe.NewName();
        return new NativeGuardianProcess(new OwnedNativeProcess(path, hash, false, pipe, host.Process.OriginalHandle), pipe);
    }
    public async Task<IAudioRouting> ConnectAsync(IGuardedRoutingProcess process, IGuardianLifetime lifetime, CancellationToken token) =>
        await GuardianPipe.ConnectAsync(((NativeGuardianProcess)process).Pipe, (RetainedProcessLifetime)lifetime, token).ConfigureAwait(false);
}
internal sealed class NativeGuardianProcess(OwnedNativeProcess owner, string pipe) : IGuardedRoutingProcess
{
    public string Pipe => pipe;
    public void Start() => owner.Start();
    public bool CreationPending => owner.CreationPending;
    public IGuardianLifetime RetainLifetime() => new RetainedProcessLifetime(owner.OriginalHandle);
    public void MarkRoutingOwnershipPossible() => owner.MarkRoutingOwnershipPossible();
    public Task StopAsync() => owner.StopAsync();
    public OriginalGuardianObservation Observation
    {
        get { bool exited = owner.HasExited; return new(owner.Created, owner.ProcessId, owner.CreationFileTime, exited, exited ? owner.ExitCode : null); }
    }
}
internal sealed class NativeRoutingWitness(ActiveMuteRollbackWitness witness) : IGuardedRoutingWitness
{
    public void Arm(RoutingLease lease, IGuardianLifetime guardian) => witness.Arm(lease, guardian);
    public ValueTask DisposeAsync() => witness.DisposeAsync();
    public async Task RestoreAsync(RoutingLease lease)
    {
        string state = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RoomFlow", "audio-restoration");
        using var endpoints = await Task.Run(() => new WindowsEndpointMute()).ConfigureAwait(false);
        await using var recovery = new WindowsEndpointMuteRouting(endpoints, state);
        await recovery.RestoreWithWitnessAsync(lease, witness, CancellationToken.None).ConfigureAwait(false);
    }
}
