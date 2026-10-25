using System.Collections.ObjectModel;
using System.ComponentModel;
using RoomFlow.AirPlay.Discovery;
using RoomFlow.Application;
using RoomFlow.Core;

namespace RoomFlow.App;

public sealed class MainWindowViewModel : INotifyPropertyChanged
{
    private readonly ISessionCoordinator _coordinator;
    private readonly MdnsReceiverDiscovery _discovery = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Dictionary<ReceiverId, ReceiverDescriptor> _physical = [];
    private readonly ReceiverDiscoveryController _discoveryLife;
    private readonly Task _startDiscovery;
    private readonly Task _health;
    private string _status = "Söker efter mottagare på nätverket…";
    public event PropertyChangedEventHandler? PropertyChanged;
    public string Status { get => _status; private set { _status = value; PropertyChanged?.Invoke(this, new(nameof(Status))); } }
    public string Detail => "Upptäckta annonser visas nedan. Ljudmotorn är ännu inte tillgänglig.";
    public ObservableCollection<LogicalReceiver> Receivers { get; } = [];
    public bool CanStart => false;
    public bool CanStop => false;
    public bool IsScanning => _discoveryLife.State == DiscoveryRunState.Running;
    public string ScanCommandName => IsScanning ? "Stoppa nätverkssökningen" : "Starta om nätverkssökningen (60 sekunder)";
    public MainWindowViewModel(ISessionCoordinator coordinator)
    {
        _coordinator = coordinator;
        _discoveryLife = new(_discovery, OnDiscoveryChangeAsync, NewObservationAsync);
        _startDiscovery = _discoveryLife.ResumeAsync();
        _health = HealthAsync();
    }

    private Task NewObservationAsync(DiscoveryDelivery delivery) => System.Windows.Application.Current.Dispatcher.InvokeAsync(() => delivery.TryApply(() =>
    {
        // A resumed observation starts fresh. This list does not own any active audio receiver state.
        _physical.Clear(); Receivers.Clear();
    }), System.Windows.Threading.DispatcherPriority.Normal, delivery.CancellationToken).Task;

    private Task OnDiscoveryChangeAsync(DiscoveryChange change, DiscoveryDelivery delivery) => System.Windows.Application.Current.Dispatcher.InvokeAsync(() => delivery.TryApply(() =>
    {
        if (change.Kind == DiscoveryChangeKind.Removed) _physical.Remove(change.Receiver.Id);
        else _physical[change.Receiver.Id] = change.Receiver;
        Receivers.Clear();
        foreach (var receiver in ReceiverProjection.Logical(_physical.Values)) Receivers.Add(receiver);
    }), System.Windows.Threading.DispatcherPriority.Normal, delivery.CancellationToken).Task;

    // P06 wires actual tray visibility events to this independent lifetime; audio must keep running.
    public Task SetDiscoveryVisibleAsync(bool visible) => visible ? _discoveryLife.ResumeAsync() : _discoveryLife.PauseAsync();
    public async Task ToggleDiscoveryAsync()
    {
        await _discoveryLife.ToggleAsync();
        NotifyDiscovery();
    }
    private void NotifyDiscovery()
    {
        PropertyChanged?.Invoke(this, new(nameof(IsScanning)));
        PropertyChanged?.Invoke(this, new(nameof(ScanCommandName)));
    }

    private async Task HealthAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(_shutdown.Token))
            {
                NotifyDiscovery();
                if (_discoveryLife.State != DiscoveryRunState.Running)
                {
                    Status = _discoveryLife.State == DiscoveryRunState.Faulted ?
                        "Nätverkssökningen misslyckades. Kontrollera LAN och öppna fönstret igen för ny sökning." :
                        "Sökningen är avslutad eller pausad. Listan visar tidigare observationer. Starta om med sökknappen.";
                    continue;
                }
                var stats = _discovery.Statistics;
                Status = stats.JoinedInterfaces == 0 ? "Inget mDNS-gränssnitt tillgängligt. Kontrollera nätverket." :
                    stats.TransportErrors > 0 || stats.Dropped > 0 || stats.CacheCapacityDrops > 0 || stats.AdvertisementLimitReached || stats.QueryLimitReached ?
                    $"{Receivers.Count} mottagarposter. Nätverkssökningen rapporterar fel eller kapacitetsgräns; resultatet kan vara ofullständigt." :
                    Receivers.Count == 0 ? "Inga mottagare upptäckta ännu. Sökningen fortsätter." : $"{Receivers.Count} mottagarposter upptäckta";
            }
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { }
    }

    public async Task CloseAsync()
    {
        await _shutdown.CancelAsync();
        await _discoveryLife.DisposeAsync();
        await _startDiscovery;
        await _health;
        _shutdown.Dispose();
        await _coordinator.CloseAsync();
    }
}
