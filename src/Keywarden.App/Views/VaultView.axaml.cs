using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keywarden.Core;
using Keywarden.Core.Vault;

namespace Keywarden.App.Views;

public sealed partial class VaultView : UserControl
{
    readonly Services _services;
    EntryRow? _revealed;
    Button? _revealButton;
    bool _discarded;
    string _undo = ""; // 剛刪除的那一筆
    // 篩選中的環境原名與類別；null 表示全部，類別的空字串表示未分類
    string? _environment, _category;

    internal SettingsView Settings { get; }
    internal AuditView Audit { get; }
    internal AuthorizationView Authorizations { get; }
    internal DeletedView Deleted { get; }

    /// <param name="tab">一開始顯示哪一頁。</param>
    public VaultView(Services services, int tab = 0)
    {
        _services = services;
        InitializeComponent();
        AuditHost.Content = Audit = new AuditView(services);
        AuthorizationHost.Content = Authorizations = new AuthorizationView(services);
        SettingsHost.Content = Settings = new SettingsView(services, RefreshAll);
        DeletedHost.Content = Deleted = new DeletedView(services, () => { ShowStatus(""); RefreshAll(); Settings.Refresh(); });
        BackupReminder.IsVisible = services.Vault.JustCreated;
        Update.Show(services.Updates);
        // 備份排程活得比畫面久，離開畫面就要取消訂閱
        AttachedToVisualTree += (_, _) => { services.Backups.Changed += ShowBackupFailure; ShowBackupFailure(); };
        DetachedFromVisualTree += (_, _) => services.Backups.Changed -= ShowBackupFailure;
        // 一直沒上鎖時，到期的項目也要從畫面消失
        var expiry = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        expiry.Tick += (_, _) => HideExpired();
        AttachedToVisualTree += (_, _) => expiry.Start();
        DetachedFromVisualTree += (_, _) => expiry.Stop();
        // 按住才顯示：Button 會自己處理滑鼠事件，所以在外層先攔
        AddHandler(PointerPressedEvent, OnRevealPressed, RoutingStrategies.Tunnel, true);
        AddHandler(PointerMovedEvent, (_, e) => { if (_revealButton is { } b && !new Rect(b.Bounds.Size).Contains(e.GetPosition(b))) HideRevealed(); }, RoutingStrategies.Tunnel, true);
        AddHandler(PointerReleasedEvent, (_, _) => HideRevealed(), RoutingStrategies.Tunnel, true);
        AddHandler(PointerCaptureLostEvent, (_, _) => HideRevealed(), RoutingStrategies.Bubble | RoutingStrategies.Direct, true);
        AddHandler(KeyDownEvent, (_, e) => { if (e.Key is Key.Space or Key.Enter) Reveal(e.Source); }, RoutingStrategies.Tunnel, true);
        AddHandler(KeyUpEvent, (_, _) => HideRevealed(), RoutingStrategies.Tunnel, true);
        AddHandler(LostFocusEvent, (_, e) => { if (e.Source == _revealButton) HideRevealed(); }, RoutingStrategies.Bubble, true);
        // 按住按鍵時切到別的視窗，收不到放開
        void OnDeactivated(object? sender, EventArgs e) => HideRevealed();
        Window? window = null;
        AttachedToVisualTree += (_, _) => { window = TopLevel.GetTopLevel(this) as Window; if (window is not null) window.Deactivated += OnDeactivated; };
        DetachedFromVisualTree += (_, _) => { if (window is not null) window.Deactivated -= OnDeactivated; window = null; };
        // 視窗太窄時讓出說明欄，內容改看名稱的提示
        SizeChanged += (_, e) => Layout.Classes.Set("narrow", e.NewSize.Width < 1000);
        RefreshAll();
        Tabs.SelectedIndex = tab;
        ShowSelection();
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
        AllCount.Text = Data.Entries.Length.ToString();
        AutomationProperties.SetName(AllButton, $"{T("全部帳密")} {AllCount.Text}");
        RefreshDeleted();
        EnvironmentNav.ItemsSource = Data.Environments.Select(d => new NavItem(d.Name, EnvironmentNames.Display(d.Name, names), Data.Entries.Count(e => e.Environment == d.Name), EntryRow.Brush(d.Color))).ToList();
        var categories = Data.Categories.Select(c => new NavItem(c, c, Data.Search("", null, c).Count())).ToList();
        if (Data.Search("", null, "").Count() is > 0 and var none) categories.Add(new("", T("未分類"), none));
        CategoryNav.ItemsSource = categories;
        CategoryTitle.IsVisible = categories.Count > 0;
        // 篩選中的項目可能剛被改名或刪除
        if (names.All(n => n != _environment)) _environment = null;
        if (_category is not null)
        {
            _category = categories.FirstOrDefault(c => EntryKey.Normalize(c.Value) == EntryKey.Normalize(_category))?.Value;
            if (_category is null) _environment = null; // 只留環境的話，可能剩下空清單
        }
        ShowSelection();
        RefreshList();
    }

    /// <summary>沒有變化就不重建清單，免得丟掉鍵盤焦點。</summary>
    internal void HideExpired()
    {
        if (_discarded || _services.Vault.Data is not { } data) return;
        var count = data.Deleted.Count(d => !d.IsExpired(_services.Time.GetUtcNow()));
        if (count != Deleted.List.ItemCount || count.ToString() != DeletedCount.Text) RefreshDeleted();
    }

    void RefreshDeleted()
    {
        Deleted.Refresh();
        DeletedCount.Text = Deleted.List.ItemCount.ToString();
        AutomationProperties.SetName(DeletedButton, $"{T("最近刪除")} {DeletedCount.Text}");
    }

    void ShowSelection()
    {
        var list = Tabs.SelectedIndex == 0;
        foreach (var i in CategoryNav.Items.Cast<NavItem>()) i.IsSelected = list && i.Value == _category;
        foreach (var i in EnvironmentNav.Items.Cast<NavItem>()) i.IsSelected = list && i.Value == _environment;
        AllButton.Classes.Set("selected", list && _category is null && _environment is null);
        AuditButton.Classes.Set("selected", Tabs.SelectedIndex == 1);
        AuthorizationButton.Classes.Set("selected", Tabs.SelectedIndex == 2);
        SettingsButton.Classes.Set("selected", Tabs.SelectedIndex == 3);
        DeletedButton.Classes.Set("selected", Tabs.SelectedIndex == 4);
    }

    void OnAll(object? sender, RoutedEventArgs e) => Filter(null, null);
    void OnCategoryNav(object? sender, RoutedEventArgs e) => Filter(Toggle(sender, _category), _environment);
    void OnEnvironmentNav(object? sender, RoutedEventArgs e) => Filter(_category, Toggle(sender, _environment));

    /// <summary>再點一次取消；從其他頁點過來時只是回到清單。</summary>
    string? Toggle(object? sender, string? current) =>
        ((NavItem)((Control)sender!).DataContext!).Value is var value && value == current && Tabs.SelectedIndex == 0 ? null : value;

    void Filter(string? category, string? environment)
    {
        if (_services.Vault.Data is null) return;
        HideUndo();
        (_category, _environment) = (category, environment);
        Tabs.SelectedIndex = 0;
        ShowSelection();
        RefreshList();
    }

    void OnAudit(object? sender, RoutedEventArgs e) => Tabs.SelectedIndex = 1;
    void OnAuthorizations(object? sender, RoutedEventArgs e) => Tabs.SelectedIndex = 2;
    void OnSettings(object? sender, RoutedEventArgs e) => Tabs.SelectedIndex = 3;
    void OnDeleted(object? sender, RoutedEventArgs e) => Tabs.SelectedIndex = 4;

    // 頁面裡的清單也會送出同一個事件；建立畫面期間左側還沒好
    void OnTabChanged(object? sender, SelectionChangedEventArgs e) { if (e.Source == Tabs && CategoryNav is not null) { HideUndo(); HideExpired(); ShowSelection(); } }

    /// <summary>上鎖或換掉這個畫面時呼叫。還沒結束的 await 可能讓畫面留在記憶體，所以先清掉內容。</summary>
    internal void Discard()
    {
        _discarded = true;
        HideRevealed();
        EntryList.ItemsSource = CategoryNav.ItemsSource = EnvironmentNav.ItemsSource = null;
        Audit.List.ItemsSource = Deleted.List.ItemsSource = Authorizations.List.ItemsSource = null;
        SearchInput.Text = "";
        Settings.ClearPasswords();
        (_category, _environment) = (null, null);
    }

    void RefreshList()
    {
        HideRevealed();
        var order = Data.Environments.Select((e, i) => (e, i)).ToDictionary(x => x.e.Name, x => x);
        EntryList.ItemsSource = Data.Search(SearchInput.Text ?? "", _environment, _category)
            .OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(e => order[e.Environment].i).ThenBy(e => e.Host, StringComparer.OrdinalIgnoreCase)
            .Select(e => new EntryRow(e, EnvironmentNames.Display(e.Environment, Data.EnvironmentNames), order[e.Environment].e.Color)).ToList();
        EmptyPanel.IsVisible = Data.Entries.IsEmpty;
        NoMatchText.IsVisible = !Data.Entries.IsEmpty && EntryList.ItemCount == 0;
    }

    void OnSearchChanged(object? sender, RoutedEventArgs e) { if (!_discarded && _services.Vault.Data is not null) { HideUndo(); RefreshList(); } }

    void OnRevealPressed(object? sender, PointerPressedEventArgs e) => Reveal(e.Source);

    void Reveal(object? source)
    {
        if ((source as Visual)?.FindAncestorOfType<Button>(true) is not { Name: "Reveal", DataContext: EntryRow row } button) return;
        HideRevealed(); // 觸控可以同時按兩列
        (_revealed, _revealButton) = (row, button);
        row.Revealed = true;
    }

    void HideRevealed()
    {
        if (_revealed is { } row) row.Revealed = false;
        (_revealed, _revealButton) = (null, null);
    }

    static CredentialEntry Entry(object? sender) => ((EntryRow)((Control)sender!).DataContext!).Entry;

    void OnCopyHost(object? sender, RoutedEventArgs e) => Copy(sender, _services.Clipboard.CopyPlainAsync(Entry(sender).Host), T("已複製主機"));
    void OnCopyAccount(object? sender, RoutedEventArgs e) => Copy(sender, _services.Clipboard.CopyPlainAsync(Entry(sender).Account), T("已複製帳號"));
    void OnCopyPassword(object? sender, RoutedEventArgs e) => Copy(sender, _services.Clipboard.CopySecretAsync(Entry(sender).Password), T("已複製密碼，30 秒後清空剪貼簿"));

    async void Copy(object? sender, Task copy, string done)
    {
        Feedback.Clear();
        var button = (Control)sender!;
        var row = button.DataContext;
        try
        {
            await copy;
            ShowStatus(done);
            if (button.DataContext == row) Feedback.Show(button, done); // 等剪貼簿時清單可能捲動過
        }
        catch (ClipboardBusyException ex) { ShowStatus(ex.Message); }
    }

    void OnAdd(object? sender, RoutedEventArgs e) => Edit(null);
    void OnEdit(object? sender, RoutedEventArgs e) => Edit(Entry(sender));

    async void Edit(CredentialEntry? entry)
    {
        if (await new EntryEditor(_services, entry, _environment, _category).ShowDialog<bool>(Owner)) Changed(T("已儲存"));
    }

    void OnDelete(object? sender, RoutedEventArgs e)
    {
        var id = Entry(sender).Id;
        try
        {
            _services.Vault.Save(Data.Delete(id, _services.Time.GetUtcNow()));
            Changed(T("已移到最近刪除"));
            (_undo, UndoButton.IsVisible) = (id, true);
        }
        catch (Exception ex) when (UserError.TryDescribe(ex, out var text)) { ShowStatus(text); }
    }

    void OnUndo(object? sender, RoutedEventArgs e)
    {
        try { _services.Vault.Save(Data.Restore(_undo, _services.Time.GetUtcNow())); Changed(T("已復原")); }
        catch (Exception ex) when (UserError.TryDescribe(ex, out var text)) { ShowStatus(text); }
    }

    /// <summary>設定頁以外的操作完成後的訊息。</summary>
    internal void ShowMessage(string text) { ShowStatus(text); Settings.RefreshHello(); }

    /// <summary>新訊息會取代上一次刪除的「復原」。</summary>
    void ShowStatus(string text) => (StatusText.Text, UndoButton.IsVisible) = (text, false);

    /// <summary>做了別的事之後就不再提供復原，免得過了很久才誤按；之後仍可到最近刪除復原。</summary>
    void HideUndo() { if (UndoButton.IsVisible) ShowStatus(""); }

    async void OnImport(object? sender, RoutedEventArgs e)
    {
        if (await _services.Files.OpenAsync(Owner) is not { } path || _discarded) return;
        if (await new ImportDialog(_services, path).ShowDialog<string?>(Owner) is { } message) Changed(message);
    }

    async void OnExport(object? sender, RoutedEventArgs e)
    {
        if (await new ExportDialog(_services).ShowDialog<string?>(Owner) is { } message) ShowStatus(message);
    }

    void Changed(string message)
    {
        if (_discarded) return;
        RefreshAll();
        Settings.Refresh();
        ShowStatus(message);
    }

    void OnLock(object? sender, RoutedEventArgs e) => _services.Vault.Lock();
    void OnReminderExport(object? sender, RoutedEventArgs e) => OnExport(sender, e);
    void OnReminderDismiss(object? sender, RoutedEventArgs e) => BackupReminder.IsVisible = _services.Vault.JustCreated = false;
}
