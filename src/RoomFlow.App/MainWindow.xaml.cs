using System.ComponentModel;
using System.Windows;

namespace RoomFlow.App;

public partial class MainWindow : Window
{
    private readonly MainWindowViewModel _viewModel;
    private bool _closing;
    private bool _cleanupComplete;

    public MainWindow(MainWindowViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
    }

    private void OnExitClick(object sender, RoutedEventArgs e) => Close();
    private async void OnScanClick(object sender, RoutedEventArgs e) => await _viewModel.ToggleDiscoveryAsync();

    // Window lifetime glue only; the coordinator owns session cancellation and cleanup.
    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_cleanupComplete) return;
        e.Cancel = true;
        if (_closing) return;
        _closing = true;
        IsEnabled = false;
        await _viewModel.CloseAsync();
        _cleanupComplete = true;
        Close();
    }
}
