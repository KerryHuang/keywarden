using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
using Keywarden.App.Broker;
using Keywarden.App.Views;
using Keywarden.Core;
using Keywarden.Core.Broker;
using Keywarden.Core.Keys;
using Keywarden.Core.Vault;

namespace Keywarden.App;

public sealed partial class App : Application
{
    /// <summary>由 Program 設定；測試環境沒有。</summary>
    internal static SingleInstance? Instance { get; set; }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) Start(desktop);
        base.OnFrameworkInitializationCompleted();
    }

    void Start(IClassicDesktopStyleApplicationLifetime desktop)
    {
        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var (paths, time) = (AppPaths.Default, TimeProvider.System);
        var vault = new VaultController(new(paths.Directory, KdfParams.Default, time), KeyStores.ForCurrentPlatform(paths.KeyService), new(UserKeys.ForCurrentPlatform(paths.KeyService), paths.Hello), new(paths.Settings), time,
            a => Dispatcher.UIThread.Post(a));
        Appearance.Apply(vault.Settings);
        MainWindow window = null!; // 下面幾個物件要用到視窗，建立順序上晚一步才指定
        var clipboard = new ClipboardGuard(new SystemClipboard(() => window.Clipboard!), time, f => Dispatcher.UIThread.Post(() => _ = f()));
        var startup = StartupRegistration.CreateDefault(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        var broker = new BrokerService(vault, new UiApprover(vault, notice => { Open(); window.ShowNotice(notice); }, time, ScreenLockWatcher.IsLocked), time);
        var backups = new BackupScheduler(vault, new BackupCopies(Environment.MachineName).Write, paths.Directory, time, a => Dispatcher.UIThread.Post(a));
        var current = typeof(App).Assembly.GetName().Version!;
        var installer = UpdateInstaller.ForCurrentInstall(AppContext.BaseDirectory);
        if (installer is not null) UpdateInstaller.RemoveOld(AppContext.BaseDirectory);
        var updates = new UpdateService(new(new(), Path.Combine(paths.Directory, "updates"), current, installer?.Suffix ?? ""), installer, broker, current, time, a => Dispatcher.UIThread.Post(a));
        window = new MainWindow(new(vault, broker, clipboard, startup, new SystemFilePicker(), time, KdfParams.Default, backups, updates)) { Icon = LoadIcon() };
        var watcher = new ScreenLockWatcher(() => Dispatcher.UIThread.Post(vault.Lock));

        void Open()
        {
            window.Show();
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Activate();
        }

        // 使用者自己打開才直接驗證；程式的要求另外決定要不要跳
        void OpenByUser() { Open(); window.PromptUnlock(); }

        // 解鎖狀態與視窗都屬於 UI 執行緒，所以要求在那裡處理；讀檔、金鑰推導與程式輸出各自在背景
        var server = new PipeServer(Wire.PipeName(paths.Directory), (message, send, cancel) => Dispatcher.UIThread.InvokeAsync(() => broker.HandleAsync(message, send, cancel)));
        server.Start();

        async void Exit()
        {
            // 結束前清掉剪貼簿裡的密碼；清不掉也不能卡住結束
            try { await clipboard.ClearIfOwnedAsync(); } catch (ClipboardBusyException) { }
            await server.DisposeAsync();
            window.CloseForExit();
            watcher.Dispose();
            backups.Dispose();
            updates.Dispose();
            vault.Dispose();
            desktop.Shutdown();
        }

        if (Instance is not null) Instance.Activated += () => Dispatcher.UIThread.Post(OpenByUser);
        // macOS：視窗關閉後再點 Dock 或 App，不會啟動第二份，而是通知執行中的這一份
        if (this.TryGetFeature<IActivatableLifetime>() is { } activatable) activatable.Activated += (_, e) => { if (e.Kind == ActivationKind.Reopen) OpenByUser(); };
        updates.ExitRequested += Exit;
        var tray = SetTray(OpenByUser, vault.Lock, Exit, () => { Open(); _ = updates.InstallAsync(); });
        updates.Changed += () => tray.Update(updates.Ready);
        vault.SettingsChanged += tray.Refresh; // 主視窗先訂閱，這時語言已套用
        if (desktop.Args?.Contains("--hidden") != true) OpenByUser();
        if (UpdateService.Describe(desktop.Args ?? [], current) is { } result) window.ShowNotice(result);
    }

    static WindowIcon LoadIcon() => new(AssetLoader.Open(new Uri("avares://Keywarden/Assets/app.png")));

    TrayMenu SetTray(Action open, Action @lock, Action exit, Action install)
    {
        var menu = new TrayMenu(open, @lock, exit, install);
        var tray = new TrayIcon { Icon = LoadIcon(), ToolTipText = "keywarden", Menu = menu.Menu };
        tray.Clicked += (_, _) => open();
        TrayIcon.SetIcons(this, [tray]);
        return menu;
    }
}
