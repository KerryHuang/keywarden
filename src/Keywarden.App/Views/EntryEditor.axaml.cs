using Avalonia;
using Avalonia.Input;
using Avalonia.Interactivity;
using Keywarden.Core;
using Keywarden.Core.Vault;

namespace Keywarden.App.Views;

public sealed partial class EntryEditor : DialogWindow
{
    readonly Services _services;
    readonly string _id;
    readonly IReadOnlyList<string> _environments; // 與選單同順序的原名

    /// <param name="environment">新增時預先選好的環境。</param>
    /// <param name="category">新增時預先填好的類別。</param>
    public EntryEditor(Services services, CredentialEntry? entry, string? environment, string? category)
    {
        (_services, _id) = (services, entry?.Id ?? "");
        InitializeComponent();
        Track(services.Vault);
        Title = entry is null ? T("新增帳密") : T("編輯帳密");
        var data = services.Vault.Data!;
        NameInput.ItemsSource = data.Entries.Select(e => e.Name).Distinct().Order().ToList();
        _environments = data.EnvironmentNames;
        EnvironmentInput.ItemsSource = _environments.Select(n => EnvironmentNames.Display(n, _environments)).ToList();
        EnvironmentInput.SelectedIndex = _environments.ToList().IndexOf(entry?.Environment ?? environment ?? "");
        CategoryInput.ItemsSource = new[] { T("資料庫"), T("作業系統"), T("網站") }.Concat(data.Categories).DistinctBy(EntryKey.Normalize).ToList();
        CategoryInput.Text = entry?.Category ?? category ?? "";
        if (entry is not null)
            (NameInput.Text, HostInput.Text, AccountInput.Text, PasswordInput.Text, DescriptionInput.Text) = (entry.Name, entry.Host, entry.Account, entry.Password, entry.Description);
        // 按住才顯示：Button 會自己處理滑鼠事件，所以要連已處理的一起收
        RevealButton.AddHandler(PointerPressedEvent, (_, _) => PasswordInput.PasswordChar = '\0', RoutingStrategies.Tunnel, true);
        RevealButton.AddHandler(PointerMovedEvent, (_, e) => { if (!new Rect(RevealButton.Bounds.Size).Contains(e.GetPosition(RevealButton))) Mask(); }, RoutingStrategies.Tunnel, true);
        RevealButton.AddHandler(PointerReleasedEvent, (_, _) => Mask(), RoutingStrategies.Tunnel, true);
        RevealButton.AddHandler(PointerCaptureLostEvent, (_, _) => Mask(), RoutingStrategies.Direct | RoutingStrategies.Bubble, true);
        Opened += (_, _) => NameInput.Focus();
        Closed += (_, _) => NameInput.ItemsSource = CategoryInput.ItemsSource = null;
    }

    void Mask() => PasswordInput.PasswordChar = '●';

    /// <summary>內建的複製不會標記機密，也不會定時清除，所以改走 ClipboardGuard。</summary>
    async void OnCopyPassword(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        try { await _services.Clipboard.CopySecretAsync(PasswordInput.SelectedText); }
        catch (ClipboardBusyException ex) { (ErrorText.Text, ErrorText.IsVisible) = (ex.Message, true); }
    }

    void OnCutPassword(object? sender, RoutedEventArgs e) => e.Handled = true;

    void OnSave(object? sender, RoutedEventArgs e)
    {
        if (_services.Vault.Data is not { } data) return;
        try
        {
            _services.Vault.Save(data.Upsert(new(_id, NameInput.Text ?? "", EnvironmentInput.SelectedIndex is >= 0 and var i ? _environments[i] : "", HostInput.Text ?? "",
                AccountInput.Text ?? "", PasswordInput.Text ?? "", DescriptionInput.Text ?? "", _services.Time.GetUtcNow()) { Category = CategoryInput.Text ?? "" }));
            Close(true);
        }
        catch (Exception ex) when (UserError.TryDescribe(ex, out var text)) { (ErrorText.Text, ErrorText.IsVisible) = (text, true); }
    }

    void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
