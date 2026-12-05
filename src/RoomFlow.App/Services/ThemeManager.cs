using System.IO;
using System.ComponentModel;
using System.Windows;
using Microsoft.Win32;

namespace RoomFlow.App.Services;

/// <summary>
/// Swaps the colour dictionary (Themes/Colors.Light|Dark.xaml) at runtime. Every brush in the UI is a
/// DynamicResource, so a swap restyles the whole app instantly. "System" follows the Windows app mode.
/// </summary>
public sealed class ThemeManager : IDisposable
{
    private readonly System.Windows.Application _app;
    private readonly UiSettings _settings;
    private ResourceDictionary? _current;

    public ThemeManager(System.Windows.Application app, UiSettings settings)
    {
        _app = app;
        _settings = settings;
        _settings.PropertyChanged += OnSettingsChanged;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        Apply();
    }

    public bool IsDark { get; private set; }
    public event EventHandler? ThemeApplied;

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(UiSettings.Theme)) Apply();
    }

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General || _settings.Theme != ThemeMode.System) return;
        _app.Dispatcher.BeginInvoke(Apply);
    }

    private void Apply()
    {
        var dark = _settings.Theme switch
        {
            ThemeMode.Dark => true,
            ThemeMode.Light => false,
            _ => SystemPrefersDark(),
        };
        var dictionary = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/RoomFlow.App;component/Themes/Colors.{(dark ? "Dark" : "Light")}.xaml", UriKind.Absolute),
        };
        var merged = _app.Resources.MergedDictionaries;
        if (_current is not null) merged.Remove(_current);
        merged.Insert(0, dictionary);
        _current = dictionary;
        IsDark = dark;
        ThemeApplied?.Invoke(this, EventArgs.Empty);
    }

    private static bool SystemPrefersDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        _settings.PropertyChanged -= OnSettingsChanged;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
    }
}
