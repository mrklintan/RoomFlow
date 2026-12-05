using System.IO;
using System.Text.Json;
using System.Collections.ObjectModel;
using System.ComponentModel;
using RoomFlow.AirPlay.Discovery;
using RoomFlow.Application;
using RoomFlow.Core;

namespace RoomFlow.App;

public sealed partial class MainWindowViewModel : INotifyPropertyChanged
{
    private System.Collections.Immutable.ImmutableArray<ReceiverId> _startingRooms = [];
    private SessionSnapshot SelectionSnapshot()
    {
        var session = _coordinator.Snapshot;
        return !_startingRooms.IsEmpty && session.Phase is not (SessionPhase.Streaming or SessionPhase.Stopping)
            ? session with { Phase = SessionPhase.Preparing, Selected = _startingRooms }
            : session;
    }
    private readonly ISessionCoordinator _coordinator;
    private readonly ReceiverRegistry _registry;
    private readonly IReceiverAuthorization? _authorization;
    private readonly ControlPreferencesController? _preferences;
    private readonly WindowPresentationPreferences? _windowPresentation;
    private readonly SanitizedDiagnostics _diagnostics;
    private string _diagnosticsStatus = "Diagnostics are saved locally only when requested.";
    public string DiagnosticsStatus { get => _diagnosticsStatus; private set { _diagnosticsStatus=value;Notify(nameof(DiagnosticsStatus)); } }
    public string PreferencesNotice => string.Join(" ",new[]{_preferences?.Notice,_windowPresentation?.Notice}.Where(value=>!string.IsNullOrEmpty(value)));
    private CancellationTokenSource? _authorizationStop;
    private bool _authorizing;
    private ExplicitSessionStart? _explicitStart;
    private string? _authorizationMessage;
    private readonly MdnsReceiverDiscovery _discovery = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly ReceiverControlDispatcher _controlDispatcher;
    private readonly Dictionary<ReceiverId, ReceiverDescriptor> _physical = [];
    private readonly ReceiverDiscoveryController _discoveryLife;
    private readonly Task _startDiscovery, _health;
    private string _status = "Scanning the network for receivers…";
    private string _detail = "Select the rooms that should receive Windows system audio.";
    private int _master = 25;
    private long _startIntent;
    private string? _controlError;
    private readonly string _exitStatusPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RoomFlow", "last-exit-status.json");
    private bool _exitAttention;
    public bool ExitAttention => _exitAttention;
    public string ExitAttentionText => "The previous exit could not confirm all audio cleanup. Check Windows output and mute settings. Any recovery journal is retained; RoomFlow has not guessed or changed those settings.";
    public void AcknowledgeExitAttention()
    {
        try { File.Delete(_exitStatusPath); _exitAttention = false; Notify(nameof(ExitAttention)); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
    private bool _starting, _closing, _discoveryClosed, _closeComplete;
    public event PropertyChangedEventHandler? PropertyChanged;
    public string Status { get => _status; private set { _status = value; Notify(nameof(Status)); Notify(nameof(StatusKind)); Notify(nameof(StatusTitle)); } }
    public string Detail { get => _detail; private set { _detail = value; Notify(nameof(Detail)); } }
    public ObservableCollection<ReceiverRowViewModel> Receivers { get; } = [];
    public bool CanStart => !_closing && !_starting && !_authorizing && _authorization?.CleanupPending != true && !_coordinator.Snapshot.IsClosed && !_coordinator.Snapshot.CleanupPending &&
        _coordinator.Snapshot.Phase is not (SessionPhase.Preparing or SessionPhase.Streaming or SessionPhase.Stopping) && Receivers.Any(r => r.Selected && r.CanSelect);
    public bool CanStop => _starting || _authorizing || _authorization?.CleanupPending == true || _coordinator.Snapshot.RoutingOwned || _coordinator.Snapshot.Phase is SessionPhase.Preparing or SessionPhase.Streaming or SessionPhase.Stopping or SessionPhase.Faulted;
    public bool CanChangeSelection => !_closing && !_starting && !_authorizing && !_coordinator.Snapshot.IsClosed && _coordinator.Snapshot.Phase is not (SessionPhase.Preparing or SessionPhase.Streaming or SessionPhase.Stopping);
    public bool CanAuthorize => CanChangeSelection && _authorization is not null && !_coordinator.Snapshot.CleanupPending && !_authorization.CleanupPending;
    public bool CanChangeControls => !_starting && !_closing && _coordinator.Snapshot.Phase is not (SessionPhase.Preparing or SessionPhase.Stopping);
    public bool IsScanning => _discoveryLife.State == DiscoveryRunState.Running;
    public string ScanCommandName => IsScanning ? "Stop network scan" : "Restart network scan (60 seconds)";
    public int MasterVolume
    {
        get => _master;
        set
        {
            if (_master == value) return;
            _ = new VolumeState(100, value);
            _master = value; _preferences?.SetMaster(value); Notify(nameof(MasterVolume));
            foreach (var row in Receivers) row.MasterChanged(value);
        }
    }
    public MainWindowViewModel(ISessionCoordinator coordinator, ReceiverRegistry? registry = null, IReceiverAuthorization? authorization = null, ControlPreferencesController? preferences = null, SanitizedDiagnostics? diagnostics = null, WindowPresentationPreferences? windowPresentation = null)
    {
        _exitAttention = File.Exists(_exitStatusPath);
        _coordinator = coordinator; _registry = registry ?? new(); _authorization = authorization;
        _preferences=preferences; _windowPresentation=windowPresentation; _master=preferences?.MasterVolume ?? 25; _diagnostics=diagnostics ?? new();
        _controlDispatcher = new(SendControlsAsync, PublishControlsAsync);
        _discoveryLife = new(_discovery, OnDiscoveryChangeAsync, NewObservationAsync);
        _startDiscovery = _discoveryLife.ResumeAsync(); _health = HealthAsync();
    }
    private Task NewObservationAsync(DiscoveryDelivery delivery) => System.Windows.Application.Current.Dispatcher.InvokeAsync(() => delivery.TryApply(() =>
    {
        _physical.Clear(); _registry.ObserveSnapshot([], []); foreach (var row in Receivers) row.MarkPreviousObservation();
        ReconcileSelection(); NotifySession();
    }), System.Windows.Threading.DispatcherPriority.Normal, delivery.CancellationToken).Task;
    private Task OnDiscoveryChangeAsync(DiscoveryChange change, DiscoveryDelivery delivery) => System.Windows.Application.Current.Dispatcher.InvokeAsync(() => delivery.TryApply(() =>
    {
        if (change.Kind == DiscoveryChangeKind.Removed) _physical.Remove(change.Receiver.Id); else _physical[change.Receiver.Id] = change.Receiver;
        var logical = ReceiverProjection.Logical(_physical.Values).ToArray();
        _registry.ObserveSnapshot(logical, _physical.Values);
        foreach (var row in Receivers.Where(r => !logical.Any(l => l.Id == r.Id))) row.MarkPreviousObservation();
        var session = SelectionSnapshot();
        foreach (var receiver in logical)
        {
            var row = Receivers.FirstOrDefault(r => r.Id == receiver.Id);
            if (row is not null) row.Refresh(receiver, session);
            else if (Receivers.Count < 512) { var added = new ReceiverRowViewModel(receiver, () => OnReceiverSelectionChanged(receiver.Id), OnRoomControlsChanged, _preferences?.For(receiver.Id), MasterVolume); Receivers.Add(added); }
        }
        ReconcileSelection(); NotifySession();
    }), System.Windows.Threading.DispatcherPriority.Normal, delivery.CancellationToken).Task;
    public Task SetDiscoveryVisibleAsync(bool visible) => visible ? _discoveryLife.ResumeAsync() : _discoveryLife.PauseAsync();
    public async Task ToggleDiscoveryAsync() { await _discoveryLife.ToggleAsync(); NotifyDiscovery(); }
    public async Task StartAsync()
    {
        ReconcileSelection();
        if (!CanStart) return;
        var selected = Receivers.Where(r => r.Selected).ToArray();
        if (selected.Any(r => !r.CanSelect)) { Status = "Rescan to resolve the incomplete receiver selection."; return; }
        _startingRooms = [.. selected.Select(row => row.Id)];
        _starting = true; long intent = ++_startIntent; _controlError = null; _authorizationMessage = null;
        foreach (var row in selected) row.ResetConfirmations();
        using var startStop = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        _authorizationStop = startStop;
        NotifySession();
        try
        {
            var start = new ExplicitSessionStart(_registry, _authorization, _coordinator);
            _explicitStart = start;
            _authorizing = _authorization is not null; NotifySession(); RefreshSessionStatus();
            var request = new SessionRequest(selected.Select(r => new ReceiverSelection(r.Id, new(r.IndividualVolume, MasterVolume), new(r.DelayMilliseconds))));
            await start.RunAsync(request, () => intent == _startIntent && !_closing, async () =>
            {
                _authorizing = false;
                await _controlDispatcher.BeginSessionAsync();
            }, startStop.Token); RefreshSessionStatus();
        }
        catch (OperationCanceledException) { }
        catch (RoomFlowException error) { _diagnostics.Record(error.Code); Status = error.Message; }
        catch (Exception) { Status = "Playback could not start. Check the receiver and audio setup."; }
        finally { _authorizationStop = null; _authorizing = false; _starting = false; _startingRooms = []; ReconcileSelection(); NotifySession(); }
    }
    public async Task StopAsync()
    {
        _startIntent++; if (_authorizationStop is not null) await _authorizationStop.CancelAsync();
        await _controlDispatcher.EndSessionAsync();
        try { if (_authorization is not null) await _authorization.StopAsync(CancellationToken.None); }
        finally { await _coordinator.StopAsync(); ReconcileSelection(); RefreshSessionStatus(); NotifySession(); }
        foreach (var row in Receivers) row.ResetConfirmations();
    }
    public async Task AuthorizeAsync(ReceiverRowViewModel row)
    {
        if (!CanAuthorize || !row.CanSelect) return;
        var info = _authorization!.GetInfo(row.Id);
        if (info.Mode != ReceiverAuthorizationMode.PinSetup) { _authorizationMessage = info.Message; RefreshSessionStatus(); return; }
        _authorizing = true; _authorizationMessage = null;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        _authorizationStop = stop; NotifySession(); RefreshSessionStatus();
        try
        {
            await _authorization!.AuthorizeAsync(row.Id, stop.Token);
            _authorizationMessage = "Receiver authorization was saved securely. Playback has not started. Select the room and press Start.";
        }
        catch (OperationCanceledException) { _authorizationMessage = "Receiver PIN setup was cancelled. Windows audio was not changed."; }
        catch (RoomFlowException error) { _authorizationMessage = error.Message; }
        catch (Exception) { _authorizationMessage = "Receiver authorization could not finish. Check the receiver and try Authorize again."; }
        finally { _authorizationStop = null; _authorizing = false; NotifySession(); RefreshSessionStatus(); }
    }
    private bool _updatingSelection;
    private void OnReceiverSelectionChanged(ReceiverId chosen)
    {
        if (_updatingSelection) return;
        _updatingSelection = true;
        try
        {
            var row = Receivers.First(r => r.Id == chosen);
            if (row.Selected)
            {
                if (!CanChangeSelection) { row.Selected = false; return; }
                foreach (var id in ReceiverSelectionPolicy.OverlappingSelections(_registry, chosen, Receivers.Where(r => r.Selected).Select(r => r.Id)))
                    Receivers.First(r => r.Id == id).Selected = false;
            }
        }
        catch (RoomFlowException) { Receivers.First(r => r.Id == chosen).Selected = false; }
        finally { _updatingSelection = false; NotifySession(); }
    }
    private void OnRoomControlsChanged(ReceiverRowViewModel row)
    {
        _preferences?.SetRoom(row.Id,new(row.IndividualVolume,row.DelayMilliseconds));
        QueueControls(row);
    }
    private void QueueControls(ReceiverRowViewModel row)
    {
        if (!row.Selected || _coordinator.Snapshot.Phase != SessionPhase.Streaming || _closing) return;
        _controlDispatcher.Submit(row.Id, new(row.IndividualVolume, MasterVolume), new(row.DelayMilliseconds));
    }
    private async Task<ReceiverControlResult> SendControlsAsync(ReceiverControlRequest request, CancellationToken token)
    {
        int? confirmed = null;
        try
        {
            confirmed = await _coordinator.SetReceiverVolumeAsync(request.Receiver, request.Volume, token).ConfigureAwait(false);
            var state = await _coordinator.SetReceiverDelayAsync(request.Receiver, request.Delay, token).ConfigureAwait(false);
            return new(request, confirmed, state);
        }
        catch (RoomFlowException error) { return new(request, confirmed, null, new(error.Code, error.Message)); }
    }
    private Task PublishControlsAsync(ReceiverControlResult result, CancellationToken token) => System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
    {
        if (!_controlDispatcher.IsCurrent(result.Request.Generation) || _coordinator.Snapshot.Phase != SessionPhase.Streaming) return;
        var row = Receivers.FirstOrDefault(r => r.Id == result.Request.Receiver);
        if (row is null) return;
        if (result.ConfirmedVolume.HasValue) row.ConfirmVolume(result.ConfirmedVolume.Value);
        if (result.Delay is not null) row.ConfirmDelay(result.Delay);
        _controlError = result.Error?.Message;
        if (_controlError is not null) Detail = _controlError;
    }, System.Windows.Threading.DispatcherPriority.Normal, token).Task;
    private void ReconcileSelection()
    {
        var session = SelectionSnapshot();
        foreach (var row in Receivers) row.ReconcileSessionSelection(session);
        var updates = ReceiverSelectionPolicy.Reconcile(_registry,
            Receivers.Select(row => new ReceiverSelectionObservation(row.Id, row.Selected)),
            session.Selected.Where(id => ReceiverSelectionPolicy.RetainsSelection(session, id)));
        foreach (var row in Receivers)
        {
            row.SetSessionActive(session.Phase == SessionPhase.Streaming && session.Selected.Contains(row.Id) ? session.Active.Contains(row.Id) : null);
            row.SetTelemetry(_coordinator.GetTelemetry(row.Id),session.Phase==SessionPhase.Streaming&&session.Selected.Contains(row.Id));
            try { if (_authorization is not null) row.SetAuthorizationInfo(_authorization.GetInfo(row.Id)); }
            catch (RoomFlowException error) { row.SetAuthorizationInfo(new(ReceiverAuthorizationMode.Blocked,error.Message)); }
        }
        foreach (var update in updates)
        {
            var row = Receivers.First(r => r.Id == update.Id);
            row.SetCatalogSelectable(update.CanSelect);
            if (update.Deselect) row.Selected = false;
        }
    }
    private void NotifySession() { Notify(nameof(CanStart)); Notify(nameof(CanStop)); Notify(nameof(CanChangeSelection)); Notify(nameof(CanChangeControls)); Notify(nameof(CanAuthorize)); }
    private void NotifyDiscovery() { RefreshAppearance(); Notify(nameof(IsScanning)); Notify(nameof(ScanCommandName)); }
    private void Notify(string property) => PropertyChanged?.Invoke(this, new(property));
    private void RefreshSessionStatus()
    {
        var snapshot = _coordinator.Snapshot;
        if (!snapshot.Errors.IsEmpty && (_explicitStart?.CoordinatorRequested != false || snapshot.CleanupPending || snapshot.RoutingOwned))
        {
            Status = snapshot.Errors[0].Message;
            Detail = snapshot.RoutingOwned ? "Audio routing still needs restoration. Use Stop to retry cleanup." : "No automatic reconnect will be attempted.";
            return;
        }
        if (_authorizing) { Status = "Authorizing the selected receiver…"; Detail = "Enter the receiver PIN only when requested, or use Stop to cancel. Existing stereo pairing and Windows audio remain unchanged."; return; }
        if (_authorizationMessage is not null) { Status = _authorizationMessage; Detail = _authorization?.CleanupPending == true ? "Use Stop to finish the original authorization cleanup before starting audio." : "Start follows the selected receiver's advertised access requirements. No automatic connection is made."; return; }
        if (snapshot.Phase is SessionPhase.Preparing or SessionPhase.Streaming or SessionPhase.Stopping)
        {
            Status = snapshot.Phase switch { SessionPhase.Preparing => "Preparing the selected rooms…", SessionPhase.Streaming => $"Sending Windows audio to {snapshot.Active.Length} room(s)", _ => "Stopping audio and restoring Windows output…" };
            Detail = snapshot.Phase == SessionPhase.Streaming ? _controlError ?? "Room controls keep their individual settings. Discovery is independent of playback." : "Connection and routing changes are owned by this session."; return;
        }
        var retainedFailure = _explicitStart?.CoordinatorRequested == false ? _explicitStart.PreparationFailure : snapshot.LastAttemptFailure;
        if (retainedFailure is not null)
        {
            Status = "Last Start failed: " + retainedFailure.Message;
            Detail = snapshot.CleanupPending || snapshot.RoutingOwned ? "Audio cleanup still needs attention. Use Stop." : "Playback is stopped. Review the receiver and Start explicitly when ready.";
            return;
        }
        var stats = _discovery.Statistics;
        if (_discoveryLife.State == DiscoveryRunState.Faulted) { Status = "Network scan failed. Check the LAN and restart the scan."; return; }
        Status = IsScanning ? stats.JoinedInterfaces == 0 ? "No mDNS interface is available. Check the network." : Receivers.Count == 0 ? "No receivers discovered yet. Scanning continues." : $"{Receivers.Count} receiver entries discovered" : "Scan finished or paused. Previous observations remain visible.";
        Detail = "Select a pair or individual endpoints; choosing an overlapping alternative replaces the earlier selection. Then Start. PIN setup is only for receivers that request it.";
    }
    private void UpdateDiagnostics()
    {
        var snapshot=_coordinator.Snapshot;
        _diagnostics.Update(snapshot,snapshot.Selected.Take(16).Select(_coordinator.GetTelemetry).OfType<ReceiverStreamTelemetry>(),_preferences?.HasUnwrittenChanges==true,_preferences?.Notice is not null,_authorization?.LastAttempt,_explicitStart);
        var current=snapshot.Errors.Select(error=>error.Code).ToHashSet();
        foreach(var code in current.Except(_observedDiagnosticErrors))_diagnostics.Record(code);
        _observedDiagnosticErrors=current;
    }
    private HashSet<ErrorCode> _observedDiagnosticErrors=[];
    public async Task ExportDiagnosticsAsync(Stream destination,CancellationToken token=default)
    {
        UpdateDiagnostics();
        try { await _diagnostics.ExportSanitizedAsync(destination,token); DiagnosticsStatus="Diagnostics saved locally. Receiver names, addresses, keys and audio are excluded."; }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or OperationCanceledException) { DiagnosticsStatus="Diagnostics could not be saved. Choose a new local destination and try again."; throw; }
    }
    public void ReportExportFailure() => DiagnosticsStatus="Diagnostics could not be saved. Choose a new local destination and try again.";
    private async Task HealthAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        try { while (await timer.WaitForNextTickAsync(_shutdown.Token)) { ReconcileSelection(); UpdateDiagnostics(); Notify(nameof(PreferencesNotice)); NotifyDiscovery(); NotifySession(); RefreshSessionStatus(); } }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { }
    }
    public async Task CloseAsync()
    {
        if (_closeComplete) return;
        _closing = true; _startIntent++;
        Task audioCleanup=Task.Run(()=>_coordinator.CloseAsync());
        Task authorizationCleanup=Task.Run(async()=>{if(_authorization is not null)await _authorization.StopAsync(CancellationToken.None);});
        var result = await BoundedShutdown.RunAsync([
            async () => { if(_preferences is not null) await _preferences.FlushAsync(); },
            async () => { if(_windowPresentation is not null) await _windowPresentation.FlushAsync(); },
            async () => { await _shutdown.CancelAsync(); if (_authorizationStop is not null) await _authorizationStop.CancelAsync(); },
            async () => { await _controlDispatcher.EndSessionAsync(); await _controlDispatcher.DisposeAsync(); },
            () => authorizationCleanup,
            () => audioCleanup,
            async () => { if (!_discoveryClosed) { await _discoveryLife.DisposeAsync(); _discoveryClosed = true; } await _startDiscovery; await _health; }
        ], TimeSpan.FromSeconds(8));
        bool clean = audioCleanup.IsCompletedSuccessfully && authorizationCleanup.IsCompletedSuccessfully && !_coordinator.Snapshot.RoutingOwned && !_coordinator.Snapshot.CleanupPending && _authorization?.CleanupPending != true;
        if (!clean)
        {
            // No receiver identifiers or secrets. Original transaction journals
            // remain authoritative and are never replaced by this UI notice.
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_exitStatusPath)!);
                File.WriteAllBytes(_exitStatusPath, JsonSerializer.SerializeToUtf8Bytes(new { schema = 1, cleanupConfirmed = false, deadlineCompleted = result.Completed }));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        // Process exit closes the retained engine job; a routing-owning sibling
        // guardian observes original UI death and runs its own restore path.
        _closeComplete = true;
    }
    public void ReportCloseFailure() { _diagnostics.Record(ErrorCode.RestoreFailed); Status = "Audio cleanup needs attention."; Detail = "Use Stop to retry cleanup. Exit remains available; a pending journal will be retained."; NotifySession(); }
    public void ReportDiscoveryFailure() { Status = "Network scan could not stop cleanly."; Detail = "Restart the scan after checking the network. Active audio has not been restarted."; }
}
