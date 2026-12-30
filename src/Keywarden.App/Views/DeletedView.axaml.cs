using Avalonia.Controls;
using Avalonia.Interactivity;
using Keywarden.Core;
using Keywarden.Core.Vault;

namespace Keywarden.App.Views;

/// <param name="Remaining">還有幾天會永久刪除。</param>
public sealed record DeletedRow(EntryRow Row, string Remaining)
{
    /// <summary>避免帳號與主機跟著預設的 ToString 寫進紀錄。</summary>
    public override string ToString() => $"DeletedRow {Row.Entry.Id}";
    public string RestoreLabel => Row.Label(T("復原"));
    public string PurgeLabel => Row.Label(T("永久刪除"));
}

/// <summary>最近刪除。不顯示密碼，要用先復原。</summary>
public sealed partial class DeletedView : UserControl
{
    readonly Services _services;
    readonly Action _changed;

    /// <param name="changed">內容有變動，請外層更新其他頁面。</param>
    public DeletedView(Services services, Action changed)
    {
        (_services, _changed) = (services, changed);
        InitializeComponent();
        // 每次切到這一頁都重算剩餘天數
        AttachedToVisualTree += (_, _) => Refresh();
    }

    internal void Refresh()
    {
        if (_services.Vault.Data is not { } data) return;
        var now = _services.Time.GetUtcNow();
        List.ItemsSource = data.Deleted.Where(d => !d.IsExpired(now)).OrderByDescending(d => d.DeletedAt).Select(d => new DeletedRow(
            new(d.Entry, EnvironmentNames.Display(d.Entry.Environment, data.EnvironmentNames), data.FindEnvironment(d.Entry.Environment)?.Color ?? ""),
            T("{0} 天", (int)Math.Ceiling((d.DeletedAt + DeletedEntry.Keep - now).TotalDays)))).ToList();
        EmptyText.IsVisible = List.ItemCount == 0;
        Titles.IsVisible = List.ItemCount > 0;
    }

    /// <summary>頁面開著的期間有項目到期。</summary>
    internal bool IsStale => _services.Vault.Data is { } data && data.Deleted.Count(d => !d.IsExpired(_services.Time.GetUtcNow())) != List.ItemCount;

    static EntryRow Row(object? sender) => ((DeletedRow)((Control)sender!).DataContext!).Row;

    void OnRestore(object? sender, RoutedEventArgs e) => Try(d => d.Restore(Row(sender).Entry.Id, _services.Time.GetUtcNow()), T("已復原"));

    async void OnPurge(object? sender, RoutedEventArgs e)
    {
        var row = Row(sender);
        if (!await ConfirmDialog.AskAsync((Window)TopLevel.GetTopLevel(this)!, _services.Vault, T("永久刪除「{0}」？之後無法復原。", string.Join(" / ", row.Entry.Name, row.EnvironmentText, row.Entry.Host, row.Entry.Account)), T("永久刪除"))) return;
        Try(d => d.Purge(row.Entry.Id), T("已永久刪除"));
    }

    void Try(Func<VaultData, VaultData> change, string done)
    {
        if (_services.Vault.Data is not { } data) return;
        try
        {
            _services.Vault.Save(change(data));
            StatusText.Text = done;
            _changed();
        }
        catch (Exception ex) when (UserError.TryDescribe(ex, out var text)) { StatusText.Text = text; Refresh(); }
    }
}
