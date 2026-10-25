using System.Windows;
using RoomFlow.Application;

namespace RoomFlow.App;

public partial class App : System.Windows.Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var coordinator = new SessionCoordinator(new UnavailableSessionPipelineFactory());
        MainWindow = new MainWindow(new MainWindowViewModel(coordinator));
        MainWindow.Show();
    }
}
