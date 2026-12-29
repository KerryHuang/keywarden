using System.Collections.ObjectModel;
using System.Security;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Keywarden.Core.Vault;

namespace Keywarden.App.Views;

public sealed record PaletteColor(string Name, string Hex)
{
    public IBrush Brush => Avalonia.Media.Color.TryParse(Hex, out var c) ? new SolidColorBrush(c) : Brushes.Gray;
}

/// <summary>設定頁的一列；OriginalName 為 null 表示還沒儲存過。</summary>
public sealed class EnvironmentRow
{
    static readonly PaletteColor[] Standard =
        [new("紅", "#D13438"), new("橘", "#C27A00"), new("綠", "#107C10"), new("藍", "#0F6CBD"), new("紫", "#5B5FC7"), new("灰", "#6E6E6E")];

    public EnvironmentRow(EnvironmentDef? env)
    {
        (OriginalName, Name, AlwaysAsk) = (env?.Name, env?.Name ?? "", env?.AlwaysAsk ?? true);
        var hex = env?.Color ?? Standard[3].Hex;
        Palette = Standard.Any(c => c.Hex == hex) ? Standard : [.. Standard, new("自訂", hex)];
        Color = Palette.First(c => c.Hex == hex);
    }

    public string? OriginalName { get; }
    public string Name { get; set; }
    public PaletteColor? Color { get; set; }
    public IReadOnlyList<PaletteColor> Palette { get; }
    public bool AlwaysAsk { get; set; }
}

public sealed partial class SettingsView : UserControl
{
    readonly Services _services;
    readonly Action _changed;
    readonly ObservableCollection<EnvironmentRow> _environments = [];
    IReadOnlyList<BackupInfo> _backups = [];
    bool _loading;

    /// <param name="changed">環境有變更，通知清單重新整理。</param>
    public SettingsView(Services services, Action changed)
    {
        (_services, _changed) = (services, changed);
        InitializeComponent();
        EnvironmentList.ItemsSource = _environments;
        Refresh();
    }

    VaultController Vault => _services.Vault;
    Window Owner => (Window)TopLevel.GetTopLevel(this)!;

    internal void Refresh()
    {
        if (Vault.Data is not { } data) return;
        _loading = true;
        var remember = Vault.Settings.RememberComputer;
        RememberText.Text = remember ? "已記住這台電腦：按一下就能解鎖，不必輸入主密碼。" : "目前每次解鎖都要輸入主密碼。可以把解鎖金鑰存進系統的認證管理員或鑰匙圈，之後按一下就解鎖。";
        RememberButton.Content = remember ? "不再記住這台電腦" : "記住這台電腦";
        AutoLockInput.Value = Vault.Settings.AutoLockMinutes;
        StartupInput.IsChecked = _services.Startup.IsEnabled;
        _environments.Clear();
        foreach (var env in data.Environments) _environments.Add(new(env));
        _backups = Vault.ListBackups();
        BackupList.ItemsSource = _backups.Select(b => b.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")).ToList();
        BackupList.SelectedIndex = 0;
        BackupPanel.IsVisible = _backups.Count > 0;
        _loading = false;
    }

    async void Run(Func<Task<string?>> action)
    {
        try { if (await action() is { } message) StatusText.Text = message; }
        catch (Exception ex) when (UserError.TryDescribe(ex, out var text)) { StatusText.Text = text; }
        catch (SecurityException) { StatusText.Text = "沒有權限變更這項設定"; }
        Refresh();
    }

    void OnRemember(object? sender, RoutedEventArgs e) => Run(async () =>
    {
        var turnOn = !Vault.Settings.RememberComputer;
        if (turnOn && (!await ConfirmDialog.AskAsync(Owner, Vault, "解鎖金鑰會存進系統的認證管理員或鑰匙圈，之後解鎖不必輸入主密碼。\n\n代價是：同一登入帳號下的惡意程式可能取得金鑰，進而讀出所有帳密。", "記住這台電腦") || Vault.Data is null)) return null;
        await Vault.SetRememberAsync(turnOn);
        return turnOn ? "已記住這台電腦" : "已刪除系統中的金鑰";
    });

    void OnAutoLockChanged(object? sender, NumericUpDownValueChangedEventArgs e)
    {
        if (_loading || e.NewValue is not { } minutes) return;
        try { Vault.UpdateSettings(Vault.Settings with { AutoLockMinutes = (int)minutes }); }
        catch (Exception ex) when (UserError.TryDescribe(ex, out var text)) { StatusText.Text = text; }
    }

    void OnStartupChanged(object? sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var enabled = StartupInput.IsChecked == true;
        Run(() => { _services.Startup.Set(enabled); return Task.FromResult<string?>(null); });
    }

    void OnAddEnvironment(object? sender, RoutedEventArgs e) => _environments.Add(new(null));
    void OnSaveEnvironment(object? sender, RoutedEventArgs e) => SaveEnvironment(Row(sender));
    void OnDeleteEnvironment(object? sender, RoutedEventArgs e) => DeleteEnvironment(Row(sender));
    static EnvironmentRow Row(object? sender) => (EnvironmentRow)((Control)sender!).DataContext!;

    internal void SaveEnvironment(EnvironmentRow row) =>
        ChangeEnvironments(d => d.UpsertEnvironment(row.OriginalName, new(row.Name, row.Color!.Hex, row.AlwaysAsk)), "環境已儲存");

    internal void DeleteEnvironment(EnvironmentRow row)
    {
        if (row.OriginalName is not { } name) { _environments.Remove(row); return; }
        ChangeEnvironments(d => d.RemoveEnvironment(name), "環境已刪除");
    }

    void ChangeEnvironments(Func<VaultData, VaultData> change, string done)
    {
        if (Vault.Data is not { } data) return;
        // 失敗時不重新整理，保留使用者正在輸入的內容
        try { Vault.Save(change(data)); }
        catch (Exception ex) when (UserError.TryDescribe(ex, out var text)) { StatusText.Text = text; return; }
        StatusText.Text = done;
        Refresh();
        _changed();
    }

    void OnChangePassword(object? sender, RoutedEventArgs e)
    {
        var (current, next, repeat) = (CurrentPasswordInput.Text ?? "", NewPasswordInput.Text ?? "", NewRepeatInput.Text ?? "");
        if (next != repeat) { StatusText.Text = "兩次輸入的密碼不同"; return; }
        Run(async () =>
        {
            ChangePasswordButton.IsEnabled = false;
            try
            {
                var warning = await Vault.ChangePasswordAsync(current, next);
                (CurrentPasswordInput.Text, NewPasswordInput.Text, NewRepeatInput.Text) = ("", "", "");
                return warning ?? "主密碼已變更";
            }
            finally { ChangePasswordButton.IsEnabled = true; }
        });
    }

    void OnRestore(object? sender, RoutedEventArgs e) => Run(async () =>
    {
        if (BackupList.SelectedIndex < 0) return null;
        var backup = _backups[BackupList.SelectedIndex];
        if (await ConfirmDialog.AskAsync(Owner, Vault, $"還原到 {backup.CreatedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss} 之前的內容？目前的檔案會改名保留，還原後要重新解鎖，事先授權也要重新建立。", "還原")) Vault.RestoreBackup(backup);
        return null;
    });
}
