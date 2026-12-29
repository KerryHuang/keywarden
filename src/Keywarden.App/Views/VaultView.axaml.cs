using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Keywarden.Core.Vault;

namespace Keywarden.App.Views;

public sealed partial class VaultView : UserControl
{
    const string All = "全部";
    readonly Services _services;
    EntryRow? _revealed;

    internal SettingsView Settings { get; }
    internal AuditView Audit { get; }
    internal AuthorizationView Authorizations { get; }

    public VaultView(Services services)
    {
        _services = services;
        InitializeComponent();
        AuditHost.Content = Audit = new AuditView(services);
        AuthorizationHost.Content = Authorizations = new AuthorizationView(services);
        SettingsHost.Content = Settings = new SettingsView(services, RefreshAll);
        BackupReminder.IsVisible = services.Vault.JustCreated;
        // 按住才顯示：Button 會自己處理滑鼠事件，所以在外層先攔
        AddHandler(PointerPressedEvent, OnRevealPressed, RoutingStrategies.Tunnel, true);
        AddHandler(PointerReleasedEvent, (_, _) => HideRevealed(), RoutingStrategies.Tunnel, true);
        AddHandler(PointerCaptureLostEvent, (_, _) => HideRevealed(), RoutingStrategies.Bubble | RoutingStrategies.Direct, true);
        RefreshAll();
    }

    VaultData Data => _services.Vault.Data ?? throw new InvalidOperationException("已上鎖");
    Window Owner => (Window)TopLevel.GetTopLevel(this)!;

    void RefreshAll()
    {
        var selected = EnvironmentFilter.SelectedItem as string;
        string[] names = [All, .. Data.Environments.Select(e => e.Name)];
        EnvironmentFilter.ItemsSource = names;
        EnvironmentFilter.SelectedItem = names.Contains(selected) ? selected : All;
        RefreshList();
    }

    void RefreshList()
    {
        HideRevealed();
        var order = Data.Environments.Select((e, i) => (e, i)).ToDictionary(x => x.e.Name, x => x);
        var environment = EnvironmentFilter.SelectedItem as string;
        EntryList.ItemsSource = Data.Search(SearchInput.Text ?? "", environment == All ? null : environment)
            .OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(e => order[e.Environment].i).ThenBy(e => e.Host, StringComparer.OrdinalIgnoreCase)
            .Select(e => new EntryRow(e, order[e.Environment].e.Color)).ToList();
        EmptyPanel.IsVisible = Data.Entries.IsEmpty;
        NoMatchText.IsVisible = !Data.Entries.IsEmpty && EntryList.ItemCount == 0;
    }

    void OnFilterChanged(object? sender, RoutedEventArgs e) { if (_services.Vault.Data is not null) RefreshList(); }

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

    void OnCopyHost(object? sender, RoutedEventArgs e) => Copy(_services.Clipboard.CopyPlainAsync(Entry(sender).Host), "已複製主機");
    void OnCopyAccount(object? sender, RoutedEventArgs e) => Copy(_services.Clipboard.CopyPlainAsync(Entry(sender).Account), "已複製帳號");
    void OnCopyPassword(object? sender, RoutedEventArgs e) => Copy(_services.Clipboard.CopySecretAsync(Entry(sender).Password), "已複製密碼，30 秒後清空剪貼簿");

    async void Copy(Task copy, string done)
    {
        try { await copy; StatusText.Text = done; }
        catch (ClipboardBusyException ex) { StatusText.Text = ex.Message; }
    }

    void OnAdd(object? sender, RoutedEventArgs e) => Edit(null);
    void OnEdit(object? sender, RoutedEventArgs e) => Edit(Entry(sender));

    async void Edit(CredentialEntry? entry)
    {
        if (await new EntryEditor(_services, entry, EnvironmentFilter.SelectedItem as string).ShowDialog<bool>(Owner)) Changed("已儲存");
    }

    async void OnDelete(object? sender, RoutedEventArgs e)
    {
        var entry = Entry(sender);
        if (!await ConfirmDialog.AskAsync(Owner, _services.Vault, $"刪除「{entry.Name}／{entry.Environment}／{entry.Account}」？", "刪除") || _services.Vault.Data is null) return;
        try { _services.Vault.Save(Data.Remove(entry.Id)); Changed("已刪除"); }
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
