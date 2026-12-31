using System.Collections.ObjectModel;
using System.Security;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Keywarden.Core;
using Keywarden.Core.Keys;
using Keywarden.Core.Update;
using Keywarden.Core.Vault;

namespace Keywarden.App.Views;

public sealed record PaletteColor(string Name, string Hex)
{
    public IBrush Brush => Avalonia.Media.Color.TryParse(Hex, out var c) ? new SolidColorBrush(c) : Brushes.Gray;
}

/// <summary>設定頁的一列；OriginalName 為 null 表示還沒儲存過。</summary>
public sealed class EnvironmentRow
{
    static PaletteColor[] Standard =>
        [new(T("紅"), "#D13438"), new(T("橘"), "#C27A00"), new(T("綠"), "#107C10"), new(T("藍"), "#0F6CBD"), new(T("紫"), "#5B5FC7"), new(T("灰"), "#6E6E6E")];

    /// <param name="all">目前所有環境的名稱。</param>
    public EnvironmentRow(EnvironmentDef? env, IReadOnlyList<string> all)
    {
        var shown = EnvironmentNames.Display(env?.Name ?? "", all);
        Hint = shown == (env?.Name ?? "") ? "" : T("顯示為「{0}」", shown);
        _saved = env;
        (OriginalName, Name, AlwaysAsk) = (env?.Name, env?.Name ?? "", env?.AlwaysAsk ?? true);
        var hex = env?.Color ?? Standard[3].Hex;
        var standard = Standard;
        Palette = standard.Any(c => c.Hex == hex) ? standard : [.. standard, new(T("自訂"), hex)];
        Color = Palette.First(c => c.Hex == hex);
    }

    readonly EnvironmentDef? _saved;
    /// <summary>有還沒儲存的修改；剛加入的空白列不算。</summary>
    public bool HasUnsaved => _saved is null ? Name.Length > 0 : (Name, Color?.Hex, AlwaysAsk) != (_saved.Name, _saved.Color, _saved.AlwaysAsk);
    public string? OriginalName { get; }
    /// <summary>清單上顯示的名稱與原名不同時的說明。</summary>
    public string Hint { get; }
    public bool HasHint => Hint.Length > 0;
    public string Name { get; set; }
    public PaletteColor? Color { get; set; }
    public IReadOnlyList<PaletteColor> Palette { get; }
    public bool AlwaysAsk { get; set; }
}

/// <summary>一個另存備份位置與目前狀態。</summary>
public sealed record BackupRow(string Folder, string Text, bool Failed)
{
    public static BackupRow From(BackupStatus s)
    {
        var last = s.LastSuccess is { } at ? T("上次備份：{0:yyyy-MM-dd HH:mm:ss}", at.ToLocalTime()) : null;
        return new(s.Folder, string.Join("\n", new[] { s.Error, last }.OfType<string>().DefaultIfEmpty(T("還沒備份"))), s.Error is not null);
    }
}

public sealed partial class SettingsView : UserControl
{
    readonly Services _services;
    readonly Action _changed;
    readonly ObservableCollection<EnvironmentRow> _environments = [];
    IReadOnlyList<BackupInfo> _backups = [];
    bool _loading, _settingHello, _downloading;
    int _helloQuery; // 先問的可能後回來，只採用最後一次

    /// <param name="changed">環境有變更，通知清單重新整理。</param>
    public SettingsView(Services services, Action changed)
    {
        (_services, _changed) = (services, changed);
        InitializeComponent();
        EnvironmentList.ItemsSource = _environments;
        VersionText.Text = $"keywarden {services.Updates.Current.ToString(3)}";
        CheckUpdateButton.IsVisible = services.Updates.Available;
        if (!services.Updates.Available) UpdateText.Text = T("不是從安裝位置執行，不會檢查更新");
        AttachedToVisualTree += (_, _) => { services.Updates.ProgressChanged += ShowDownload; services.Updates.Changed += ShowDownload; ShowDownload(); };
        AttachedToVisualTree += (_, _) => { Vault.SettingsChanged += RefreshHello; RefreshHello(); };
        DetachedFromVisualTree += (_, _) => Vault.SettingsChanged -= RefreshHello;
        DetachedFromVisualTree += (_, _) => { services.Updates.ProgressChanged -= ShowDownload; services.Updates.Changed -= ShowDownload; };
        // 備份排程活得比畫面久，離開畫面就要取消訂閱
        AttachedToVisualTree += (_, _) => { services.Backups.Changed += RefreshFolders; RefreshFolders(); };
        DetachedFromVisualTree += (_, _) => services.Backups.Changed -= RefreshFolders;
        Refresh();
    }

    VaultController Vault => _services.Vault;
    Window Owner => (Window)TopLevel.GetTopLevel(this)!;

    /// <summary>有還沒儲存的環境設定。</summary>
    internal bool HasUnsaved => _environments.Any(e => e.HasUnsaved);

    internal void Refresh()
    {
        if (Vault.Data is not { } data) return;
        _loading = true;
        RefreshHello();
        ThemeInput.SelectedIndex = (int)Vault.Settings.Theme;
        LanguageInput.SelectedIndex = (int)Vault.Settings.Language;
        AutoLockInput.Value = Vault.Settings.AutoLockMinutes;
        StartupInput.IsChecked = _services.Startup.IsEnabled;
        _environments.Clear();
        foreach (var env in data.Environments) _environments.Add(new(env, data.EnvironmentNames));
        _backups = Vault.ListBackups();
        BackupList.ItemsSource = _backups.Select(b => b.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")).ToList();
        BackupList.SelectedIndex = 0;
        BackupListPanel.IsVisible = OpenFolderButton.IsVisible = _backups.Count > 0;
        DefaultFolderText.Text = Vault.BackupDirectory;
        RefreshFolders();
        _loading = false;
    }

    void RefreshFolders() => FolderList.ItemsSource = _services.Backups.Status.Select(BackupRow.From).ToList();

    internal void ClearPasswords() => (CurrentPasswordInput.Text, NewPasswordInput.Text, NewRepeatInput.Text) = ("", "", "");

    internal void ShowBackups() => Dispatcher.UIThread.Post(() => BackupPanel.BringIntoView(), DispatcherPriority.Background);

    void Run(Func<Task<string?>> action) => Run(action, Refresh);

    async void Run(Func<Task<string?>> action, Action refresh)
    {
        try { if (await action() is { } message) StatusText.Text = message; }
        catch (Exception ex) when (UserError.TryDescribe(ex, out var text)) { StatusText.Text = text; }
        catch (SecurityException) { StatusText.Text = T("沒有權限變更這項設定"); }
        refresh();
    }

    /// <summary>只更新 Hello 的部分，保留還沒儲存的環境設定。</summary>
    internal async void RefreshHello()
    {
        if (Vault.State != VaultState.Unlocked) return;
        var query = ++_helloQuery;
        var enabled = Vault.HelloEnabled;
        HelloButton.Content = enabled ? T("關閉 {0} 解鎖", UserKeys.Name) : T("用 {0} 解鎖", UserKeys.Name);
        HelloButton.IsEnabled = false;
        ForgetButton.IsVisible = Vault.Settings.RememberComputer;
        var status = enabled ? UserKeyStatus.Available : await Vault.GetHelloStatusAsync();
        if (query != _helloQuery || enabled != Vault.HelloEnabled || _settingHello) return; // 查詢途中已改變，由後來的那次更新
        HelloButton.IsEnabled = status == UserKeyStatus.Available;
        HelloText.Text = enabled ? T("已開啟。解鎖時用 {0} 驗證，主密碼留作備用。", UserKeys.Name) : status switch
        {
            UserKeyStatus.Available => T("目前要輸入主密碼解鎖。開啟後改用 {0} 驗證；上鎖時程式與 AI 要用帳密，也會先請你驗證。", UserKeys.Name),
            UserKeyStatus.None => T("這台電腦還沒有設定 {0}。請先到系統設定啟用，再回來開啟。", UserKeys.Name),
            _ => T("現在不能使用 {0}，請稍後再試。遠端連線時不能設定。", UserKeys.Name),
        };
        if (enabled && Vault.Settings.RememberComputer) HelloText.Text += T(" 0.4.0 留下的舊金鑰還沒刪掉，請按「不再記住這台電腦」。");
    }

    void OnHello(object? sender, RoutedEventArgs e) => Run(async () =>
    {
        _settingHello = true;
        HelloButton.IsEnabled = false;
        try
        {
            if (!Vault.HelloEnabled) return DescribeSetup(await Vault.EnableHelloAsync());
            await Vault.DisableHelloAsync();
            return T("已關閉 {0} 解鎖", UserKeys.Name);
        }
        finally { _settingHello = false; }
    }, RefreshHello);

    void OnForget(object? sender, RoutedEventArgs e) => Run(async () =>
    {
        await Vault.ForgetLegacyAsync();
        return T("已刪除系統中的金鑰");
    }, RefreshHello);

    /// <summary>設定 Hello 的結果；已上鎖時為 null，畫面不再使用。</summary>
    internal static string? DescribeSetup(HelloResult result) => result switch
    {
        HelloResult.Unlocked => T("已開啟 {0} 解鎖", UserKeys.Name),
        HelloResult.Superseded => null,
        HelloResult.Canceled => T("沒有完成驗證，{0} 解鎖沒有開啟", UserKeys.Name),
        _ => T("現在不能使用 {0}，解鎖沒有開啟", UserKeys.Name),
    };

    void OnAutoLockChanged(object? sender, NumericUpDownValueChangedEventArgs e)
    {
        if (e.NewValue is { } minutes) Update(s => s with { AutoLockMinutes = (int)minutes });
    }

    void OnThemeChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ThemeInput.SelectedIndex is >= 0 and var i) Update(s => s with { Theme = (Core.Theme)i });
    }

    void OnLanguageChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (LanguageInput.SelectedIndex is >= 0 and var i) Update(s => s with { Language = (Language)i });
    }

    void Update(Func<Settings, Settings> change)
    {
        if (_loading) return;
        try { Vault.UpdateSettings(change(Vault.Settings)); }
        catch (Exception ex) when (UserError.TryDescribe(ex, out var text)) { StatusText.Text = text; Refresh(); }
    }

    /// <summary>切換語言會重建畫面，把鍵盤焦點放回原來的選項。</summary>
    internal void FocusLanguage() => Dispatcher.UIThread.Post(() => LanguageInput.ContainerFromIndex(LanguageInput.SelectedIndex)?.Focus());

    void OnStartupChanged(object? sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var enabled = StartupInput.IsChecked == true;
        Run(() => { _services.Startup.Set(enabled); return Task.FromResult<string?>(null); });
    }

    void OnAddEnvironment(object? sender, RoutedEventArgs e) => _environments.Add(new(null, []));
    void OnSaveEnvironment(object? sender, RoutedEventArgs e) => SaveEnvironment(Row(sender));
    void OnDeleteEnvironment(object? sender, RoutedEventArgs e) => DeleteEnvironment(Row(sender));
    static EnvironmentRow Row(object? sender) => (EnvironmentRow)((Control)sender!).DataContext!;

    internal void SaveEnvironment(EnvironmentRow row) =>
        ChangeEnvironments(d => d.UpsertEnvironment(row.OriginalName, new(row.Name, row.Color!.Hex, row.AlwaysAsk)), T("環境已儲存"));

    internal void DeleteEnvironment(EnvironmentRow row)
    {
        if (row.OriginalName is not { } name) { _environments.Remove(row); return; }
        ChangeEnvironments(d => d.RemoveEnvironment(name), T("環境已刪除"));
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
        if (next != repeat) { StatusText.Text = T("兩次輸入的密碼不同"); return; }
        Run(async () =>
        {
            ChangePasswordButton.IsEnabled = false;
            try
            {
                var warning = await Vault.ChangePasswordAsync(current, next);
                ClearPasswords();
                return warning ?? T("主密碼已變更");
            }
            finally { ChangePasswordButton.IsEnabled = true; }
        });
    }

    void OnRestore(object? sender, RoutedEventArgs e) => Run(async () =>
    {
        if (BackupList.SelectedIndex < 0) return null;
        var backup = _backups[BackupList.SelectedIndex];
        if (await ConfirmDialog.AskAsync(Owner, Vault, T("還原到 {0:yyyy-MM-dd HH:mm:ss} 之前的內容？目前的檔案會改名保留，還原後要重新解鎖，事先授權也要重新建立。", backup.CreatedAt.ToLocalTime()), T("還原"))) Vault.RestoreBackup(backup);
        return null;
    });

    void OnRestoreFile(object? sender, RoutedEventArgs e) => Run(async () =>
    {
        if (await _services.Files.OpenBackupAsync(Owner) is not { } path || Vault.Data is null) return null;
        if (await ConfirmDialog.AskAsync(Owner, Vault, T("用「{0}」取代目前的保管檔？目前的檔案會改名保留，還原後要重新解鎖，事先授權也要重新建立。", path), T("還原"))) await Vault.RestoreFileAsync(path);
        return null;
    });

    void OnAddFolder(object? sender, RoutedEventArgs e) => Run(async () =>
    {
        if (await _services.Files.FolderAsync(Owner) is { } folder) _services.Backups.Add(folder);
        return null;
    });

    /// <summary>背景下載時也顯示；看過進度的人要知道結果。</summary>
    void ShowDownload()
    {
        var updates = _services.Updates;
        if (updates.Progress is { } p)
            UpdateText.Text = T("正在下載新版… {0}", p.Total is { } total ? $"{Math.Min(100, p.Received * 100 / total)}%" : $"{p.Received >> 20} MB");
        else if (_downloading)
            UpdateText.Text = !updates.LastCheckFailed && updates.Ready is { } ready ? T("新版 {0} 已備妥", ready.Version.ToString(3)) : T("下載沒有完成，稍後會自動再試");
        _downloading = updates.Progress is not null;
    }

    async void OnCheckUpdate(object? sender, RoutedEventArgs e)
    {
        CheckUpdateButton.IsEnabled = false;
        UpdateText.Text = T("正在檢查…");
        ShowDownload(); // 背景已在下載
        try
        {
            UpdateText.Text = await Vault.WhileUnlocked(_services.Updates.CheckAsync()) switch
            {
                CheckFailed failed => failed.Reason,
                Ready ready => T("新版 {0} 已備妥", ready.Version.ToString(3)),
                _ => T("已是最新版"),
            };
        }
        catch (OperationCanceledException) { return; } // 已上鎖，這個畫面不再使用；下載會繼續
        CheckUpdateButton.IsEnabled = true;
    }

    void OnRemoveFolder(object? sender, RoutedEventArgs e)
    {
        var folder = ((BackupRow)((Control)sender!).DataContext!).Folder;
        Run(() => { _services.Backups.Remove(folder); return Task.FromResult<string?>(null); });
    }

    async void OnOpenFolder(object? sender, RoutedEventArgs e) => await Owner.Launcher.LaunchDirectoryInfoAsync(new(Vault.BackupDirectory));
}
