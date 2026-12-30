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
        // 安裝程式正在換檔案，這時啟動會載入新舊混合的檔案；裝完它會重開。先持有上面的再檢查，兩邊才不會同時通過
        if (OperatingSystem.IsWindows() && Mutex.TryOpenExisting("keywarden-installing", out var installing)) { installing.Dispose(); return 0; }
        if (OperatingSystem.IsMacOS()) MacDisplay.WaitUntilAwake();
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect();
}
