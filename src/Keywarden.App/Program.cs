using Avalonia;
using Keywarden.Core;

namespace Keywarden.App;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        using var instance = SingleInstance.TryAcquire(AppPaths.Default.InstanceLock);
        if (instance is null) return SingleInstance.NotifyExisting(AppPaths.Default.InstanceLock) ? 0 : 1;
        App.Instance = instance;
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect();
}
