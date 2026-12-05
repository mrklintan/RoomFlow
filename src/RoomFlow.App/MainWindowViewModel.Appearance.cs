using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Input;
using RoomFlow.App.Infrastructure;
using RoomFlow.App.Services;
using RoomFlow.Core;

namespace RoomFlow.App;

public enum StatusKind { Scanning, Idle, Warning, Error }

public sealed class DiagnosticItem(string label) : ObservableObject
{
    private string _value = "";
    public string Label { get; } = label;
    public string Value { get => _value; set => SetProperty(ref _value, value); }
    public bool IsWarning => false;
}

public sealed partial class MainWindowViewModel
{
    public UiSettings Settings { get; private set; } = new();
    public ICollectionView? ReceiversView { get; private set; }
    public IReadOnlyList<DiagnosticItem> Diagnostics { get; } =
        [new("Receiver entries"), new("Network interfaces")];
    public bool HasReceivers => Receivers.Count > 0;
    public int ReceiverCount => Receivers.Count;
    public bool ShowEmptyState => ReceiversView?.IsEmpty ?? true;
    public bool ShowScanAgain => !IsScanning && !HasReceivers;
    public string EmptyTitle => HasReceivers ? "No matching receivers" : "No receivers discovered";
    public string EmptyHint => HasReceivers ? "Try a different search." : "Connect your receivers to the same network and scan.";
    public string ScanButtonText => IsScanning ? "Stop scan" : "Scan";
    public string TransportHint => CanStart ? "Start playback" : "Select an available receiver";
    public StatusKind StatusKind => _coordinator.Snapshot.Phase == SessionPhase.Faulted ||
        _discoveryLife.State == RoomFlow.Application.DiscoveryRunState.Faulted ? StatusKind.Error :
        IsScanning ? StatusKind.Scanning : StatusKind.Idle;
    public string StatusTitle => StatusKind == StatusKind.Error ? "Needs attention" : IsScanning ? "Scanning" : "Not scanning";

    private bool _isSettingsOpen;
    private bool _isSearchOpen;
    private string _filterText = "";
    public bool IsSettingsOpen
    {
        get => _isSettingsOpen;
        set { if (_isSettingsOpen == value) return; _isSettingsOpen = value; Notify(nameof(IsSettingsOpen)); }
    }
    public bool IsSearchOpen
    {
        get => _isSearchOpen;
        set
        {
            if (_isSearchOpen == value) return;
            _isSearchOpen = value;
            if (!value) FilterText = "";
            Notify(nameof(IsSearchOpen));
        }
    }
    public string FilterText
    {
        get => _filterText;
        set
        {
            if (_filterText == value) return;
            _filterText = value;
            ReceiversView?.Refresh();
            Notify(nameof(FilterText));
            RefreshAppearance();
        }
    }

    public ICommand ToggleScanCommand { get; private set; } = null!;
    public ICommand CloseSettingsCommand { get; private set; } = null!;
    public ICommand OpenSearchCommand { get; private set; } = null!;
    public ICommand CloseSearchCommand { get; private set; } = null!;
    public ICommand ToggleDiagnosticsCommand { get; private set; } = null!;
    public ICommand DismissNoticeCommand { get; private set; } = null!;
    public ICommand EscapeCommand { get; private set; } = null!;

    internal void InitializeAppearance(UiSettings settings)
    {
        Settings = settings;
        var view = CollectionViewSource.GetDefaultView(Receivers);
        view.Filter = item => item is ReceiverRowViewModel row &&
            row.DisplayName.Contains(FilterText.Trim(), StringComparison.CurrentCultureIgnoreCase);
        ReceiversView = view;
        Receivers.CollectionChanged += (_, _) => RefreshAppearance();
        ToggleScanCommand = new AsyncRelayCommand(async () =>
        {
            try { await ToggleDiscoveryAsync(); }
            catch (Exception) { ReportDiscoveryFailure(); }
        });
        CloseSettingsCommand = new RelayCommand(() => IsSettingsOpen = false);
        OpenSearchCommand = new RelayCommand(() => IsSearchOpen = true, () => HasReceivers && !IsSettingsOpen);
        CloseSearchCommand = new RelayCommand(() => IsSearchOpen = false);
        ToggleDiagnosticsCommand = new RelayCommand(() => Settings.ShowDiagnostics = !Settings.ShowDiagnostics);
        DismissNoticeCommand = new RelayCommand(() => Settings.ShowEngineNotice = false);
        EscapeCommand = new RelayCommand(() =>
        {
            if (IsSettingsOpen) IsSettingsOpen = false;
            else IsSearchOpen = false;
        });
    }

    private void RefreshAppearance()
    {
        Diagnostics[0].Value = ReceiverCount.ToString(System.Globalization.CultureInfo.CurrentCulture);
        Diagnostics[1].Value = _discovery.Statistics.JoinedInterfaces.ToString(System.Globalization.CultureInfo.CurrentCulture);
        foreach (var property in new[] { nameof(HasReceivers), nameof(ReceiverCount), nameof(ShowEmptyState),
            nameof(ShowScanAgain), nameof(EmptyTitle), nameof(EmptyHint), nameof(ScanButtonText),
            nameof(StatusKind), nameof(StatusTitle), nameof(TransportHint) })
            Notify(property);
    }
}
