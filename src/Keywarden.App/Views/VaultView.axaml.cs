using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Keywarden.Core;
using Keywarden.Core.Vault;

namespace Keywarden.App.Views;

public sealed partial class VaultView : UserControl
{
    readonly Services _services;
    EntryRow? _revealed;
    string? _environment; // 篩選中的環境原名；null 表示全部

    internal SettingsView Settings { get; }
    internal AuditView Audit { get; }
    internal AuthorizationView Authorizations { get; }

    /// <param name="tab">一開始顯示哪一頁。</param>
    public VaultView(Services services, int tab = 0)
    {
        _services = services;
        InitializeComponent();
        AuditHost.Content = Audit = new AuditView(services);
        AuthorizationHost.Content = Authorizations = new AuthorizationView(services);
        SettingsHost.Content = Settings = new SettingsView(services, RefreshAll);
        BackupReminder.IsVisible = services.Vault.JustCreated;
        Update.Show(services.Updates);
        // 備份排程活得比畫面久，離開畫面就要取消訂閱
        AttachedToVisualTree += (_, _) => { services.Backups.Changed += ShowBackupFailure; ShowBackupFailure(); };
        DetachedFromVisualTree += (_, _) => services.Backups.Changed -= ShowBackupFailure;
        // 按住才顯示：Button 會自己處理滑鼠事件，所以在外層先攔
        AddHandler(PointerPressedEvent, OnRevealPressed, RoutingStrategies.Tunnel, true);
        AddHandler(PointerReleasedEvent, (_, _) => HideRevealed(), RoutingStrategies.Tunnel, true);
        AddHandler(PointerCaptureLostEvent, (_, _) => HideRevealed(), RoutingStrategies.Bubble | RoutingStrategies.Direct, true);
        RefreshAll();
        Tabs.SelectedIndex = tab;
    }

    VaultData Data => _services.Vault.Data ?? throw new InvalidOperationException(T("已上鎖"));
    Window Owner => (Window)TopLevel.GetTopLevel(this)!;

    void ShowBackupFailure()
    {
        var failed = _services.Backups.Status.Where(s => s.Error is not null).Select(s => s.Folder).ToList();
        BackupFailure.IsVisible = failed.Count > 0;
        BackupFailureText.Text = T("無法另存備份到 {0}，會自動重試。", string.Join(T("、"), failed));
    }

    void OnShowBackups(object? sender, RoutedEventArgs e)
    {
        Tabs.SelectedIndex = 3;
        Settings.ShowBackups();
    }

    void RefreshAll()
    {
        var names = Data.EnvironmentNames;
        var selected = names.ToList().IndexOf(_environment ?? "") + 1; // 第 0 項是「全部」，找不到也回到它
        EnvironmentFilter.ItemsSource = names.Select(n => EnvironmentNames.Display(n, names)).Prepend(T("全部")).ToList();
        EnvironmentFilter.SelectedIndex = selected;
        _environment = selected == 0 ? null : names[selected - 1];
        RefreshList();
    }

    void RefreshList()
    {
        HideRevealed();
        var order = Data.Environments.Select((e, i) => (e, i)).ToDictionary(x => x.e.Name, x => x);
        EntryList.ItemsSource = Data.Search(SearchInput.Text ?? "", _environment)
            .OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(e => order[e.Environment].i).ThenBy(e => e.Host, StringComparer.OrdinalIgnoreCase)
            .Select(e => new EntryRow(e, EnvironmentNames.Display(e.Environment, Data.EnvironmentNames), order[e.Environment].e.Color)).ToList();
        EmptyPanel.IsVisible = Data.Entries.IsEmpty;
        NoMatchText.IsVisible = !Data.Entries.IsEmpty && EntryList.ItemCount == 0;
    }

    void OnFilterChanged(object? sender, RoutedEventArgs e)
    {
        // 更換選項時會先送來 -1，等選好再更新
        if (_services.Vault.Data is not { } data || EnvironmentFilter.SelectedIndex < 0) return;
        _environment = EnvironmentFilter.SelectedIndex == 0 ? null : data.Environments[EnvironmentFilter.SelectedIndex - 1].Name;
        RefreshList();
    }

    void OnRevealPressed(object? sender, PointerPressedEventArgs e)
    {
        if ((e.Source as Avalonia.Visual)?.FindAncestorOfType<Button>(true) is not { Name: "Reveal", DataContext: EntryRow row }) return;
        _revealed = row;
        row.Revealed = true;
    }

    void HideRevealed()
    {
        if (_revealed is { } row) row.Revealed = false;
        _revealed = null;
    }

    static CredentialEntry Entry(object? sender) => ((EntryRow)((Control)sender!).DataContext!).Entry;

    void OnCopyHost(object? sender, RoutedEventArgs e) => Copy(_services.Clipboard.CopyPlainAsync(Entry(sender).Host), T("已複製主機"));
    void OnCopyAccount(object? sender, RoutedEventArgs e) => Copy(_services.Clipboard.CopyPlainAsync(Entry(sender).Account), T("已複製帳號"));
    void OnCopyPassword(object? sender, RoutedEventArgs e) => Copy(_services.Clipboard.CopySecretAsync(Entry(sender).Password), T("已複製密碼，30 秒後清空剪貼簿"));

    async void Copy(Task copy, string done)
    {
        try { await copy; StatusText.Text = done; }
        catch (ClipboardBusyException ex) { StatusText.Text = ex.Message; }
    }

    void OnAdd(object? sender, RoutedEventArgs e) => Edit(null);
    void OnEdit(object? sender, RoutedEventArgs e) => Edit(Entry(sender));

    async void Edit(CredentialEntry? entry)
    {
        if (await new EntryEditor(_services, entry, _environment).ShowDialog<bool>(Owner)) Changed(T("已儲存"));
    }

    async void OnDelete(object? sender, RoutedEventArgs e)
    {
        var entry = Entry(sender);
        if (!await ConfirmDialog.AskAsync(Owner, _services.Vault, T("刪除「{0}」？", string.Join(" / ", entry.Name, EnvironmentNames.Display(entry.Environment, Data.EnvironmentNames), entry.Account)), T("刪除")) || _services.Vault.Data is null) return;
        try { _services.Vault.Save(Data.Remove(entry.Id)); Changed(T("已刪除")); }
        catch (Exception ex) when (UserError.TryDescribe(ex, out var text)) { StatusText.Text = text; }
    }

    async void OnImport(object? sender, RoutedEventArgs e)
    {
        if (await _services.Files.OpenAsync(Owner) is not { } path || _services.Vault.Data is null) return;
        if (await new ImportDialog(_services, path).ShowDialog<string?>(Owner) is { } message) Changed(message);
    }

    async void OnExport(object? sender, RoutedEventArgs e)
    {
        if (await new ExportDialog(_services).ShowDialog<string?>(Owner) is { } message) StatusText.Text = message;
    }

    void Changed(string message)
    {
        if (_services.Vault.Data is null) return;
        RefreshAll();
        Settings.Refresh();
        StatusText.Text = message;
    }

    void OnLock(object? sender, RoutedEventArgs e) => _services.Vault.Lock();
    void OnReminderExport(object? sender, RoutedEventArgs e) => OnExport(sender, e);
    void OnReminderDismiss(object? sender, RoutedEventArgs e) => BackupReminder.IsVisible = _services.Vault.JustCreated = false;
}
