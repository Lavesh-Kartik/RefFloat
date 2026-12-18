using System.Windows;
using RefFloat.Services;

namespace RefFloat;

public partial class App : Application
{
    internal TempSessionStore? SessionStore { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        SessionStore = new TempSessionStore();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SessionStore = null;
        base.OnExit(e);
    }
}
