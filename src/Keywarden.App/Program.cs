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
        // 安裝程式以此判斷是否已結束；程式結束時由系統釋放
        Mutex? running = null;
        if (OperatingSystem.IsWindows()) try { running = new(false, "keywarden-running"); } catch (UnauthorizedAccessException) { /* 以不同權限執行的已持有 */ }
        using var _ = running;
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect();
}
