using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using RoomFlow.App.Infrastructure;

namespace RoomFlow.App.Services;

public enum ThemeMode { System, Light, Dark }

/// <summary>
/// Per-user, purely visual preferences. Persisted to %AppData%\RoomFlow\ui-settings.json.
/// Nothing here influences audio or discovery behaviour.
/// </summary>
public sealed class UiSettings : ObservableObject
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string? _path;
    private ThemeMode _theme = ThemeMode.System;
    private bool _compactRows;
    private bool _alwaysOnTop;
    private bool _showEngineNotice = true;
    private bool _showDiagnostics;

    public UiSettings() { }
    private UiSettings(string path) => _path = path;

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RoomFlow", "ui-settings.json");

    public ThemeMode Theme { get => _theme; set { if (SetProperty(ref _theme, value)) Save(); } }
    public bool CompactRows { get => _compactRows; set { if (SetProperty(ref _compactRows, value)) Save(); } }
    public bool AlwaysOnTop { get => _alwaysOnTop; set { if (SetProperty(ref _alwaysOnTop, value)) Save(); } }
    public bool ShowEngineNotice { get => _showEngineNotice; set { if (SetProperty(ref _showEngineNotice, value)) Save(); } }
    public bool ShowDiagnostics { get => _showDiagnostics; set { if (SetProperty(ref _showDiagnostics, value)) Save(); } }

    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }

    public static UiSettings Load(string? path = null)
    {
        path ??= DefaultPath;
        var settings = new UiSettings(path);
        try
        {
            if (!File.Exists(path)) return settings;
            var data = JsonSerializer.Deserialize<Data>(File.ReadAllText(path), Json);
            if (data is null) return settings;
            settings._theme = Enum.IsDefined(data.Theme) ? data.Theme : ThemeMode.System;
            settings._compactRows = data.CompactRows;
            settings._alwaysOnTop = data.AlwaysOnTop;
            settings._showEngineNotice = data.ShowEngineNotice;
            settings._showDiagnostics = data.ShowDiagnostics;
            settings.WindowWidth = data.WindowWidth;
            settings.WindowHeight = data.WindowHeight;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Corrupt or unreadable preferences must never stop the app from starting.
        }
        return settings;
    }

    public void Save()
    {
        if (_path is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var data = new Data(_theme, _compactRows, _alwaysOnTop, _showEngineNotice, _showDiagnostics, WindowWidth, WindowHeight);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(data, Json));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Preferences are best-effort; failing to persist them is not worth interrupting the user.
        }
    }

    private sealed record Data(
        ThemeMode Theme = ThemeMode.System,
        bool CompactRows = false,
        bool AlwaysOnTop = false,
        bool ShowEngineNotice = true,
        bool ShowDiagnostics = false,
        double? WindowWidth = null,
        double? WindowHeight = null);
}
