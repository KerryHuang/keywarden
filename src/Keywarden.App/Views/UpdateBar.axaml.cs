using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Keywarden.App.Views;

/// <summary>新版備妥時出現在主畫面與解鎖畫面上方。</summary>
public sealed partial class UpdateBar : UserControl
{
    UpdateService? _updates;

    public UpdateBar()
    {
        InitializeComponent();
        IsVisible = false;
    }

    public void Show(UpdateService updates)
    {
        _updates = updates;
        AttachedToVisualTree += (_, _) => { updates.Changed += Refresh; Refresh(); };
        DetachedFromVisualTree += (_, _) => updates.Changed -= Refresh;
    }

    void Refresh()
    {
        var (ready, problem) = (_updates!.Ready, _updates.Problem);
        IsVisible = ready is not null || problem is not null;
        InstallButton.IsVisible = ready is not null;
        MessageText.Text = _updates.Installing ? T("正在更新，完成後會自動重新開啟") : problem ?? T("新版 {0} 已備妥", ready?.Version.ToString(3));
    }

    async void OnInstall(object? sender, RoutedEventArgs e) => await _updates!.InstallAsync();
}
