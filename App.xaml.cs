using System.Windows;

namespace SurfaceKeyboard;

public partial class App : Application
{
    private static Mutex? _mutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        // Hanya satu instance yang boleh berjalan.
        _mutex = new Mutex(true, "SurfaceKeyboard.SingleInstance", out bool created);
        if (!created)
        {
            Shutdown();
            return;
        }
        base.OnStartup(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _mutex?.ReleaseMutex();
        _mutex?.Dispose();
        base.OnExit(e);
    }
}
