using System.Collections.ObjectModel;
using System.ComponentModel;
using RoomFlow.AirPlay.Discovery;
using RoomFlow.Core;

namespace RoomFlow.App;

public sealed class MainWindowViewModel : INotifyPropertyChanged
{
    private readonly ISessionCoordinator _coordinator;
    private readonly MdnsReceiverDiscovery _discovery = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Dictionary<ReceiverId, ReceiverDescriptor> _physical = [];
    private readonly Task _watch;
    private readonly Task _health;
    private bool _failed;
    private string _status = "Söker efter mottagare på nätverket…";
    public event PropertyChangedEventHandler? PropertyChanged;
    public string Status { get => _status; private set { _status = value; PropertyChanged?.Invoke(this, new(nameof(Status))); } }
    public string Detail => "Upptäckta annonser visas nedan. Ljudmotorn är ännu inte tillgänglig.";
    public ObservableCollection<LogicalReceiver> Receivers { get; } = [];
    public bool CanStart => false;
    public bool CanStop => false;
    public MainWindowViewModel(ISessionCoordinator coordinator)
    {
        _coordinator = coordinator;
        _watch = WatchAsync();
        _health = HealthAsync();
    }

    private async Task WatchAsync()
    {
        try
        {
            await foreach (var change in _discovery.WatchAsync(_shutdown.Token))
            {
                if (change.Kind == DiscoveryChangeKind.Removed) _physical.Remove(change.Receiver.Id);
                else _physical[change.Receiver.Id] = change.Receiver;
                Receivers.Clear();
                foreach (var receiver in ReceiverProjection.Logical(_physical.Values)) Receivers.Add(receiver);
            }
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { }
        catch (Exception ex) when (ex is RoomFlowException or System.Net.Sockets.SocketException or System.Net.NetworkInformation.NetworkInformationException)
        {
            _failed = true;
            Receivers.Clear();
            Status = "Nätverkssökningen misslyckades. Kontrollera LAN och brandväggens åtkomst för RoomFlow.";
        }
    }

    private async Task HealthAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(_shutdown.Token))
            {
                if (_failed) continue;
                var stats = _discovery.Statistics;
                Status = stats.JoinedInterfaces == 0 ? "Inget mDNS-gränssnitt tillgängligt. Kontrollera nätverket." :
                    stats.TransportErrors > 0 || stats.Dropped > 0 || stats.CacheCapacityDrops > 0 || stats.AdvertisementLimitReached ?
                    $"{Receivers.Count} mottagarposter. Nätverkssökningen rapporterar fel eller kapacitetsgräns; resultatet kan vara ofullständigt." :
                    Receivers.Count == 0 ? "Inga mottagare upptäckta ännu. Sökningen fortsätter." : $"{Receivers.Count} mottagarposter upptäckta";
            }
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { }
    }

    public async Task CloseAsync()
    {
        await _shutdown.CancelAsync();
        await Task.WhenAll(_watch, _health);
        _shutdown.Dispose();
        await _coordinator.CloseAsync();
    }
}
