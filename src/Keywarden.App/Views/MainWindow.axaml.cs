using Avalonia.Controls;

namespace Keywarden.App.Views;

/// <summary>依解鎖狀態切換內容。上鎖時整個畫面丟棄，不保留任何已解密的內容。</summary>
public sealed partial class MainWindow : Window
{
    readonly Services _services;
    bool _exiting;

    public MainWindow(Services services)
    {
        _services = services;
        InitializeComponent();
        Activity.Track(this, services.Vault);
        services.Vault.StateChanged += Render;
        services.Vault.SettingsChanged += OnSettingsChanged;
        services.Updates.Changed += OnUpdateChanged;
        services.Updates.Unsaved = () => OwnedWindows.Count > 0 ? T("請先處理還沒完成的視窗，再更新") : (Content as VaultView)?.Settings.HasUnsaved == true ? T("設定頁有還沒儲存的環境，請先儲存，或上鎖以捨棄") : null;
        Closing += (_, e) =>
        {
            // 使用者關閉視窗只是隱藏；系統關機或從選單結束才真的關
            if (_exiting || e.CloseReason is WindowCloseReason.OSShutdown or WindowCloseReason.ApplicationShutdown) return;
            e.Cancel = true;
            Hide();
        };
        Render();
    }

    public void CloseForExit()
    {
        _exiting = true;
        _services.Vault.StateChanged -= Render;
        _services.Vault.SettingsChanged -= OnSettingsChanged;
        _services.Updates.Changed -= OnUpdateChanged;
        Close();
    }

    /// <summary>已上鎖時，在解鎖畫面說明為什麼跳出來。</summary>
    public void ShowNotice(string text) => (Content as UnlockView)?.ShowNotice(text);

    /// <summary>安裝期間不能再編輯，否則會遺失。</summary>
    void OnUpdateChanged() => IsEnabled = !_services.Updates.Installing;

    void OnSettingsChanged()
    {
        if (!Appearance.Apply(_services.Vault.Settings)) return;
        Render((Content as VaultView)?.Tabs.SelectedIndex ?? 0);
        (Content as VaultView)?.Settings.FocusLanguage();
    }

    void Render() => Render(0);

    void Render(int tab)
    {
        foreach (var dialog in OwnedWindows.ToList()) dialog.Close();
        (Content as VaultView)?.Discard();
        Content = _services.Vault.State == VaultState.Unlocked ? new VaultView(_services, tab) : new UnlockView(_services);
    }
}
