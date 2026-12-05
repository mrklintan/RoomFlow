using System.ComponentModel;
using RoomFlow.Core;
using RoomFlow.Application;

namespace RoomFlow.App;

public sealed class ReceiverRowViewModel(LogicalReceiver receiver, Action selectionChanged,
    Action<ReceiverRowViewModel> controlsChanged, RoomControlPreference? savedControls = null, int initialMaster = 25) : INotifyPropertyChanged
{
    private LogicalReceiver _receiver = receiver;
    private bool _selected;
    private int _individual = savedControls?.IndividualVolume ?? 20;
    private int _master = new VolumeState(100, initialMaster).Master;
    private int _delay = savedControls?.DelayMilliseconds ?? 0;
    private int? _confirmedVolume;
    private DelayState? _delayState;
    private ReceiverAuthorizationInfo _authorization = new(ReceiverAuthorizationMode.Blocked, "Waiting for receiver authentication capabilities.");
    private ReceiverStreamTelemetry? _telemetry;
    private bool _telemetryIsLive;
    public bool NeedsPinSetup => _authorization.Mode == ReceiverAuthorizationMode.PinSetup;
    public string AuthorizationText => _authorization.Message;
    public string PlaybackText => _telemetry is { PreparationClock.IsDefaultOrEmpty: false } && _telemetry.PreparationClock.Any(clock => clock.Stage ==1) ? "Clock preparation timed out. Bounded member clock observations are available in diagnostics." : _telemetry is not null && !_telemetryIsLive && _telemetry.Fault==0 ? "Last session measurements are retained." : _telemetry is null ? "No measured audio delivery yet." : !_telemetry.Active
        ? _telemetry.Fault switch { 1 => "This room stopped because its audio queue fell behind.", 2 => "This room lost its receiver connection.", 3 => "This room stopped because encoding failed.", 4 => "This room stopped because timing could not be maintained.", _ => "Last session measurements are retained." }
        : _telemetry.NonzeroSamples == 0 ? "No non-silent system audio measured yet."
        : _telemetry.SentUnits == 0 ? "System audio detected; waiting for receiver delivery."
        : "Audio signal has been sent. Check sound at the receiver.";
    public string SignalText => _telemetry is null ? "Signal delivery has not been measured." :
        $"Input {_telemetry.InputFrames} frames | {_telemetry.NonzeroSamples} nonzero samples | peak {_telemetry.Peak} | MF {_telemetry.EncodedUnits} units | sent {_telemetry.SentUnits} units" + (_telemetry.Fault == 0 ? "" : $" | path fault {_telemetry.Fault}");
    public void SetAuthorizationInfo(ReceiverAuthorizationInfo info) { if (_authorization == info) return; _authorization = info; Notify(nameof(NeedsPinSetup)); Notify(nameof(AuthorizationText)); }
    public void SetTelemetry(ReceiverStreamTelemetry? telemetry,bool isLiveSession=false)
    {
        _telemetry = telemetry; _telemetryIsLive=isLiveSession; Notify(nameof(SignalText)); Notify(nameof(PlaybackText));
        if (isLiveSession && telemetry is { Active: true })
        {
            ConfirmVolume(telemetry.Volume);
            ConfirmDelay(new(Id, new(DelayMilliseconds), new(telemetry.AppliedDelay), telemetry.DelaySettled && telemetry.AppliedDelay == DelayMilliseconds ? DelayTransitionState.Applied : DelayTransitionState.Applying));
        }
    }
    private bool _observed = true;
    private bool? _sessionActive;
    private bool _catalogSelectable = true;
    private bool _futureTargetChanged;
    private string? _retainedDisplayName;
    public event PropertyChangedEventHandler? PropertyChanged;
    public ReceiverId Id => _receiver.Id;
    public string DisplayName => _retainedDisplayName ?? _receiver.DisplayName;
    public string Status => _futureTargetChanged ? "Current session keeps its original targets. Select the updated target again after Stop." : _sessionActive.HasValue ? _sessionActive.Value ? "Streaming | " + _receiver.Status : "Disconnected from this session | no reconnect" : _observed ? _receiver.Status : "Previous observation | " + _receiver.Status;
    public bool CanSelect => _catalogSelectable && _receiver.Grouping is ReceiverGrouping.Single or ReceiverGrouping.AdvertisedPair;
    public long ControlVersion { get; private set; }
    public bool Selected
    {
        get => _selected;
        set
        {
            if (_selected == value || value && !CanSelect) return;
            _selected = value;
            Notify(nameof(Selected));
            selectionChanged();
        }
    }
    public int IndividualVolume
    {
        get => _individual;
        set
        {
            if (_individual == value) return;
            _ = new VolumeState(value, 100);
            _individual = value;
            ControlVersion++;
            Notify(nameof(IndividualVolume));
            Notify(nameof(RequestedEffectivePercent));
            Notify(nameof(ConfirmedVolumeText));
            controlsChanged(this);
        }
    }
    public int DelayMilliseconds
    {
        get => _delay;
        set
        {
            if (_delay == value) return;
            _ = new ReceiverDelay(value);
            _delay = value;
            ControlVersion++;
            Notify(nameof(DelayMilliseconds));
            Notify(nameof(DelayText));
            controlsChanged(this);
        }
    }
    public string ConfirmedVolumeText => _confirmedVolume.HasValue ? $"Engine confirmed {_confirmedVolume.Value}%" : "Level not yet confirmed";
    public int RequestedEffectivePercent => new VolumeState(_individual, _master).RequestedEffective;
    public string DelayText => _delayState?.Applied is { } applied ?
        $"{_delay} ms requested | {applied.Milliseconds} ms engine applied" : $"{_delay} ms requested";
    public void ConfirmVolume(int effective) { _ = new VolumeState(_individual, _master, effective); _confirmedVolume = effective; Notify(nameof(ConfirmedVolumeText)); }
    public void ConfirmDelay(DelayState state) { if (state.Receiver != Id) throw new ArgumentException("The delay result belongs to another receiver.", nameof(state)); _delayState = state; Notify(nameof(DelayText)); }
    public void Refresh(LogicalReceiver logical, SessionSnapshot? session = null)
    {
        bool changedTarget = _receiver.Grouping != logical.Grouping || !_receiver.Members.OrderBy(id => id.Value, StringComparer.Ordinal).SequenceEqual(logical.Members.OrderBy(id => id.Value, StringComparer.Ordinal));
        if (changedTarget)
        {
            _futureTargetChanged = true;
            if (session is not null && ReceiverSelectionPolicy.RetainsSelection(session, Id)) _retainedDisplayName ??= _receiver.DisplayName;
        }
        _receiver = logical;
        ReconcileSessionSelection(session ?? SessionSnapshot.Initial);
        _observed = true;
        Notify(nameof(DisplayName));
        Notify(nameof(Status));
        Notify(nameof(CanSelect));
    }
    public void ReconcileSessionSelection(SessionSnapshot session)
    {
        if (!_futureTargetChanged || ReceiverSelectionPolicy.RetainsSelection(session, Id)) return;
        _futureTargetChanged = false; _retainedDisplayName = null; Selected = false;
        Notify(nameof(DisplayName)); Notify(nameof(Status));
    }
    public void SetSessionActive(bool? active) { if (_sessionActive == active) return; _sessionActive = active; Notify(nameof(Status)); }
    public void MarkPreviousObservation() { _observed = false; Notify(nameof(Status)); }
    public void SetCatalogSelectable(bool selectable) { if (_catalogSelectable == selectable) return; _catalogSelectable = selectable; Notify(nameof(CanSelect)); }
    public void MasterChanged(int master) { _ = new VolumeState(_individual, master); _master = master; ControlVersion++; Notify(nameof(RequestedEffectivePercent)); controlsChanged(this); }
    public void ResetConfirmations() { _confirmedVolume = null; _delayState = null; Notify(nameof(ConfirmedVolumeText)); Notify(nameof(DelayText)); }
    private void Notify(string property) => PropertyChanged?.Invoke(this, new(property));
}
