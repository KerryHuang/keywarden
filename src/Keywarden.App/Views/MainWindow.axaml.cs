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
        Close();
    }

    /// <summary>已上鎖時，在解鎖畫面說明為什麼跳出來。</summary>
    public void ShowNotice(string text) => (Content as UnlockView)?.ShowNotice(text);

    void Render()
    {
        foreach (var dialog in OwnedWindows.ToList()) dialog.Close();
        Content = _services.Vault.State == VaultState.Unlocked ? new VaultView(_services) : new UnlockView(_services.Vault);
    }
}
