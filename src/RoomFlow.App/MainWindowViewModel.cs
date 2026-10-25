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
    private string _status = "Scanning the network for receivers…";
    public event PropertyChangedEventHandler? PropertyChanged;
    public string Status { get => _status; private set { _status = value; PropertyChanged?.Invoke(this, new(nameof(Status))); } }
    public string Detail => "Discovered advertisements are shown below. The audio engine is not available yet.";
    public ObservableCollection<LogicalReceiver> Receivers { get; } = [];
    public bool CanStart => false;
    public bool CanStop => false;
    public bool IsScanning => _discoveryLife.State == DiscoveryRunState.Running;
    public string ScanCommandName => IsScanning ? "Stop network scan" : "Restart network scan (60 seconds)";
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
                        "Network scan failed. Check the LAN and restart the scan." :
                        "Scan finished or paused. The list shows previous observations. Use Restart network scan to scan again.";
                    continue;
                }
                var stats = _discovery.Statistics;
                Status = stats.JoinedInterfaces == 0 ? "No mDNS interface is available. Check the network." :
                    stats.TransportErrors > 0 || stats.Dropped > 0 || stats.CacheCapacityDrops > 0 || stats.AdvertisementLimitReached || stats.QueryLimitReached ?
                    $"{Receivers.Count} receiver entries. The network scan reported errors or capacity limits; results may be incomplete." :
                    Receivers.Count == 0 ? "No receivers discovered yet. Scanning continues." : $"{Receivers.Count} receiver entries discovered";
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
