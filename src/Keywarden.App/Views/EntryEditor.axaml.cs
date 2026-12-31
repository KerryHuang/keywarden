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
    bool _hostTouched; // 使用者自己填過主機；清空就恢復自動帶入
    bool _suggesting;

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
        GenerateButton.IsVisible = entry is null;
        HostInput.PropertyChanged += (_, e) => { if (e.Property == Avalonia.Controls.ComboBox.TextProperty && !_suggesting) _hostTouched = !string.IsNullOrEmpty(HostInput.Text); };
        SuggestHost();
        NameInput.TextChanged += (_, _) => SuggestHost();
        EnvironmentInput.SelectionChanged += (_, _) => SuggestHost();
        // 按住才顯示：Button 會自己處理滑鼠事件，所以要連已處理的一起收
        RevealButton.AddHandler(PointerPressedEvent, (_, _) => PasswordInput.PasswordChar = '\0', RoutingStrategies.Tunnel, true);
        RevealButton.AddHandler(PointerMovedEvent, (_, e) => { if (!new Rect(RevealButton.Bounds.Size).Contains(e.GetPosition(RevealButton))) Mask(); }, RoutingStrategies.Tunnel, true);
        RevealButton.AddHandler(PointerReleasedEvent, (_, _) => Mask(), RoutingStrategies.Tunnel, true);
        RevealButton.AddHandler(PointerCaptureLostEvent, (_, _) => Mask(), RoutingStrategies.Direct | RoutingStrategies.Bubble, true);
        Opened += (_, _) => NameInput.Focus();
        Closed += (_, _) => NameInput.ItemsSource = CategoryInput.ItemsSource = HostInput.ItemsSource = null;
    }

    string Environment => EnvironmentInput.SelectedIndex is >= 0 and var i ? _environments[i] : "";

    /// <summary>列出同名帳密的主機；新增時還會帶入，但不蓋掉使用者自己填的。</summary>
    void SuggestHost()
    {
        if (IsClosed || _services.Vault.Data is not { } data) return;
        var (hosts, pick) = data.HostsFor(NameInput.Text ?? "", Environment);
        var text = HostInput.Text ?? "";
        if (_id.Length == 0 && !_hostTouched) text = pick ?? "";
        _suggesting = true;
        HostInput.ItemsSource = hosts; // 換選單會清掉文字，所以之後再填
        HostInput.Text = text;
        _suggesting = false;
    }

    void OnGenerate(object? sender, RoutedEventArgs e)
    {
        PasswordInput.Text = PasswordGenerator.Create();
        Feedback.Show(GenerateButton, T("已產生新密碼")); // 遮住時每次都是一樣長的圓點
    }

    void Mask() => PasswordInput.PasswordChar = '●';

    /// <summary>內建的複製不會標記機密，也不會定時清除，所以改走 ClipboardGuard。</summary>
    async void OnCopyPassword(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        try { await _services.Clipboard.CopySecretAsync(PasswordInput.SelectedText); Feedback.Show(PasswordInput, T("已複製密碼，30 秒後清空剪貼簿")); }
        catch (ClipboardBusyException ex) { (ErrorText.Text, ErrorText.IsVisible) = (ex.Message, true); }
    }

    void OnCutPassword(object? sender, RoutedEventArgs e) => e.Handled = true;

    void OnSave(object? sender, RoutedEventArgs e)
    {
        if (_services.Vault.Data is not { } data) return;
        try
        {
            _services.Vault.Save(data.Upsert(new(_id, NameInput.Text ?? "", Environment, HostInput.Text ?? "",
                AccountInput.Text ?? "", PasswordInput.Text ?? "", DescriptionInput.Text ?? "", _services.Time.GetUtcNow()) { Category = CategoryInput.Text ?? "" }));
            Close(true);
        }
        catch (Exception ex) when (UserError.TryDescribe(ex, out var text)) { (ErrorText.Text, ErrorText.IsVisible) = (text, true); }
    }

    void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
