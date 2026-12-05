using System.Windows.Media.Animation;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using RoomFlow.App.Services;

using System.IO;
using RoomFlow.Application;

namespace RoomFlow.App;

public partial class MainWindow : Window
{
    private readonly MainWindowViewModel _viewModel;
    private readonly ThemeManager _themes;
    private readonly WindowPresentationPreferences _presentation;
    private readonly System.Windows.Forms.NotifyIcon _tray;
    private readonly System.Windows.Forms.ToolStripMenuItem _trayStop;
    private readonly System.Drawing.Icon _trayIcon;
    private bool _closing, _cleanupComplete;

    public MainWindow(MainWindowViewModel viewModel,WindowPresentationPreferences presentation, ThemeManager themes, UiSettings settings)
    {
        _viewModel = viewModel;
        _presentation = presentation;
        _themes = themes;
        viewModel.InitializeAppearance(settings);
        DataContext = viewModel;
        InitializeComponent();
        RestoreSize(settings);
        _themes.ThemeApplied += OnThemeApplied;
        SourceInitialized += (_, _) => ApplyWindowChrome();
        _trayIcon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!)
            ?? (System.Drawing.Icon)System.Drawing.SystemIcons.Application.Clone();
        _tray = new() { Icon = _trayIcon, Text = "RoomFlow", Visible = false };
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Open RoomFlow", null, async (_, _) => await OpenFromTrayAsync());
        _trayStop = new("Stop audio", null, async (_, _) => await StopSafelyAsync()) { Enabled = false };
        menu.Items.Add(_trayStop);
        menu.Items.Add("Exit", null, (_, _) => Close());
        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += async (_, _) => await OpenFromTrayAsync();
        _viewModel.PropertyChanged += OnViewModelChanged;
        WindowState=RestoredWindowState;
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(MainWindowViewModel.IsSettingsOpen)) UpdateDrawer();
        if (args.PropertyName == nameof(MainWindowViewModel.CanStop)) _trayStop.Enabled = _viewModel.CanStop;
    }
    private async void OnExportDiagnosticsClick(object sender, RoutedEventArgs e)
    {
        var dialog=new Microsoft.Win32.SaveFileDialog{Title="Save local diagnostics",Filter="JSON report (*.json)|*.json",FileName="RoomFlow-diagnostics-"+DateTime.Now.ToString("yyyyMMdd-HHmmss",System.Globalization.CultureInfo.InvariantCulture)+".json",DefaultExt=".json",AddExtension=true,OverwritePrompt=false};
        if(dialog.ShowDialog(this)!=true)return;
        try
        {
            await using var file=new FileStream(dialog.FileName,FileMode.CreateNew,FileAccess.Write,FileShare.None,4096,FileOptions.Asynchronous);
            await _viewModel.ExportDiagnosticsAsync(file);await file.FlushAsync();
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or OperationCanceledException){_viewModel.ReportExportFailure();}
    }
    private void OnExitClick(object sender, RoutedEventArgs e) => Close();
    private async void OnStartClick(object sender, RoutedEventArgs e)
    {
        try { await _viewModel.StartAsync(); }
        catch (Exception) { _viewModel.ReportCloseFailure(); }
    }
    private async void OnStopClick(object sender, RoutedEventArgs e) => await StopSafelyAsync();
    private async void OnAuthorizeClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ReceiverRowViewModel row }) await _viewModel.AuthorizeAsync(row);
    }
    private async Task StopSafelyAsync()
    {
        try { await _viewModel.StopAsync(); }
        catch (Exception) { _viewModel.ReportCloseFailure(); }
    }
    private async void OnScanClick(object sender, RoutedEventArgs e)
    {
        try { await _viewModel.ToggleDiscoveryAsync(); }
        catch (Exception) { _viewModel.ReportDiscoveryFailure(); }
    }
    private async void OnWindowStateChanged(object? sender, EventArgs args)
    {
        if (_closing) return;
        if(WindowState is WindowState.Normal or WindowState.Maximized){_presentation.RecordVisibleMode(WindowState==WindowState.Maximized);return;}
        if (WindowState != WindowState.Minimized) return;
        Hide();
        _tray.Visible = true;
        try { await _viewModel.SetDiscoveryVisibleAsync(false); }
        catch (Exception)
        {
            WindowState = RestoredWindowState;
            Show();
            _tray.Visible = false;
            _viewModel.ReportDiscoveryFailure();
        }
    }
    private WindowState RestoredWindowState => _presentation.Maximized?WindowState.Maximized:WindowState.Normal;
    private async Task OpenFromTrayAsync()
    {
        if (_cleanupComplete) return;
        WindowState = RestoredWindowState;
        Show();
        Activate();
        _tray.Visible = false;
        if (_closing) return;
        try { await _viewModel.SetDiscoveryVisibleAsync(true); }
        catch (Exception) { _viewModel.ReportDiscoveryFailure(); }
    }

    private void OnExitAttentionClick(object sender, RoutedEventArgs e) => _viewModel.AcknowledgeExitAttention();

    private async void OnClosing(object? sender, CancelEventArgs args)
    {
        if (_cleanupComplete) return;
        args.Cancel = true;
        if (_closing) return;
        _closing = true;
        IsEnabled = false;
        SaveSize();
        try { await _viewModel.CloseAsync(); }
        catch (Exception) { _viewModel.ReportCloseFailure(); }
        finally
        {
            _cleanupComplete = true;
            _viewModel.PropertyChanged -= OnViewModelChanged;
            _themes.ThemeApplied -= OnThemeApplied;
            _tray.Dispose(); _trayIcon.Dispose();
            Close();
        }
    }
    private void RestoreSize(UiSettings settings)
    {
        // Only restore a size that still fits on the current desktop (monitors come and go).
        if (settings.WindowWidth is double w && settings.WindowHeight is double h &&
            w >= MinWidth && h >= MinHeight &&
            w <= SystemParameters.WorkArea.Width && h <= SystemParameters.WorkArea.Height)
        {
            Width = w;
            Height = h;
        }
    }

    private void OnSettingsExecuted(object sender, System.Windows.Input.ExecutedRoutedEventArgs e) =>
        _viewModel.IsSettingsOpen = !_viewModel.IsSettingsOpen;

    private void OnExitExecuted(object sender, System.Windows.Input.ExecutedRoutedEventArgs e) => Close();

    private void OnSearchBoxVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
            Dispatcher.BeginInvoke(() => { SearchBox.Focus(); SearchBox.SelectAll(); }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void SaveSize()
    {
        if (WindowState != WindowState.Normal) return;
        _viewModel.Settings.WindowWidth = ActualWidth;
        _viewModel.Settings.WindowHeight = ActualHeight;
        _viewModel.Settings.Save();
    }

    // ---- Native title bar: follow the app theme (best effort; older Windows builds ignore it) ----------------

    private void OnThemeApplied(object? sender, EventArgs e) => ApplyWindowChrome();

    private void ApplyWindowChrome()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        try
        {
            var dark = _themes.IsDark ? 1 : 0;
            DwmSetWindowAttribute(hwnd, DwmUseImmersiveDarkMode, ref dark, sizeof(int));
            SetColorAttribute(hwnd, DwmCaptionColor, "BgBrush");
            SetColorAttribute(hwnd, DwmTextColor, "TextBrush");
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // Not available on this Windows version; the standard title bar is fine.
        }
    }

    private void SetColorAttribute(IntPtr hwnd, int attribute, string brushKey)
    {
        if (TryFindResource(brushKey) is not SolidColorBrush brush) return;
        var colorRef = brush.Color.R | (brush.Color.G << 8) | (brush.Color.B << 16);
        DwmSetWindowAttribute(hwnd, attribute, ref colorRef, sizeof(int));
    }

    private const int DwmUseImmersiveDarkMode = 20;
    private const int DwmCaptionColor = 35;
    private const int DwmTextColor = 36;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private void UpdateDrawer()
    {
        bool open = _viewModel.IsSettingsOpen;
        bool wasVisible = SettingsOverlay.Visibility == Visibility.Visible;
        double offset = wasVisible ? DrawerOffset.X : Drawer.ActualWidth > 0 ? Drawer.ActualWidth : Drawer.Width;
        double opacity = wasVisible ? DrawerScrim.Opacity : 0;
        SettingsOverlay.Visibility = Visibility.Visible;
        MainContent.IsEnabled = false;
        SettingsOverlay.IsHitTestVisible = open;
        var duration = TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation ? 200 : 0);
        double targetOffset = open ? 0 : Drawer.Width;
        var slide = new DoubleAnimation(offset, targetOffset, duration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        slide.Completed += (_, _) =>
        {
            if (_viewModel.IsSettingsOpen != open) return;
            DrawerOffset.X = targetOffset;
            DrawerOffset.BeginAnimation(TranslateTransform.XProperty, null);
            if (open)
            {
                DrawerCloseButton.Focus();
            }
            else
            {
                SettingsOverlay.Visibility = Visibility.Collapsed;
                MainContent.IsEnabled = true;
                SettingsButton.Focus();
            }
        };
        DrawerScrim.BeginAnimation(OpacityProperty, new DoubleAnimation(opacity, open ? 1 : 0, duration));
        DrawerOffset.BeginAnimation(TranslateTransform.XProperty, slide);
    }
}
