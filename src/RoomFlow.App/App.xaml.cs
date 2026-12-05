using System.Windows;
using RoomFlow.App.Services;
using RoomFlow.Application;
using System.IO;
using RoomFlow.AirPlay.Runtime;
using RoomFlow.WindowsAudio;

namespace RoomFlow.App;

public partial class App : System.Windows.Application
{
    private ThemeManager? _themes;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Length > 0)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            int code = await GuardedRoutingSession.RunHelperAsync(e.Args);
            Shutdown(code); return;
        }
        var settings = UiSettings.Load();
        _themes = new ThemeManager(this, settings);
        var registry = new ReceiverRegistry();
        string state = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RoomFlow");
        var preferences=new ControlPreferencesController(new JsonControlPreferencesStore(Path.Combine(state,"controls")));
        await preferences.InitializeAsync();
        var windowPresentation=new WindowPresentationPreferences(new JsonWindowPresentationStore(Path.Combine(state,"presentation")));
        await windowPresentation.InitializeAsync();
        string? fingerprint=null;
        try
        {
            string manifest=Path.Combine(AppContext.BaseDirectory,"roomflow-host-manifest.json");
            if(new FileInfo(manifest).Length is >0 and <=8192)
            { using var document=System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(manifest));fingerprint=document.RootElement.GetProperty("SourceManifestSha256").GetString(); }
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException) { }
        var diagnostics=new SanitizedDiagnostics(fingerprint);
        var credentials = new WindowsCredentialStore(Path.Combine(state, "credentials"), new DpapiUserSecretProtector());
        var authorization = new ControllerAuthorizationService(registry, credentials, new ReceiverPinPrompt(), AppContext.BaseDirectory, Path.Combine(state, "authorization"));
        var coordinator = new SessionCoordinator(new NativeSessionPipelineFactory(registry, authorization));
        MainWindow = new MainWindow(new MainWindowViewModel(coordinator, registry, authorization, preferences, diagnostics, windowPresentation),windowPresentation,_themes,settings);
        MainWindow.Show();
    }
    protected override void OnExit(ExitEventArgs e)
    {
        _themes?.Dispose();
        base.OnExit(e);
    }
}
