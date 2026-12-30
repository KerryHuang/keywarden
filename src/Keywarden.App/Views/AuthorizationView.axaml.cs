using Avalonia.Controls;
using Avalonia.Interactivity;
using Keywarden.Core;
using Keywarden.Core.Broker;

namespace Keywarden.App.Views;

/// <param name="Period">「長期」或限時允許的到期時間。</param>
/// <param name="Active">帳密已改指到別處，或環境改為每次都要核准時，授權雖在但不生效。</param>
public sealed record AuthorizationRow(string Period, UseRequest Request, string Credential, bool Active, Action Revoke)
{
    public string Command => Describe.Command(Request);
    public string Details => Describe.Details(Request);
    public bool HasNote => !Active;
    public string Note => T("帳密或環境設定已變更，目前不生效");
}

public sealed partial class AuthorizationView : UserControl
{
    readonly Services _services;

    public AuthorizationView(Services services)
    {
        _services = services;
        InitializeComponent();
        AttachedToVisualTree += (_, _) => { services.Broker.Changed += Refresh; Refresh(); };
        DetachedFromVisualTree += (_, _) => services.Broker.Changed -= Refresh;
    }

    void Refresh()
    {
        if (_services.Vault.Data is not { } data) return;
        string Credential(UseRequest r) => Describe.Credential(r, EnvironmentNames.Display(r.Environment, data.EnvironmentNames));
        List.ItemsSource = data.Authorizations.Select(a => new AuthorizationRow(T("長期"), a.Request, Credential(a.Request), data.IsAuthorized(a.Request), () => _services.Vault.Save(_services.Vault.Data!.Revoke(a.Id))))
            .Concat(_services.Broker.Grants.Select(g => new AuthorizationRow(T("到 {0:HH:mm}", g.Until.ToLocalTime()), g.Request, Credential(g.Request), data.CanAuthorize(g.Request), () => _services.Broker.RevokeGrant(g)))).ToList();
        EmptyText.IsVisible = List.ItemCount == 0;
        RevokeAllButton.IsEnabled = List.ItemCount > 0;
    }

    void Try(Action action)
    {
        try { action(); StatusText.Text = T("已撤銷，執行中的程式不受影響"); }
        catch (Exception ex) when (UserError.TryDescribe(ex, out var text)) { StatusText.Text = text; }
        Refresh();
    }

    void OnRevoke(object? sender, RoutedEventArgs e)
    {
        var row = (AuthorizationRow)((Control)sender!).DataContext!;
        if (_services.Vault.Data is not null) Try(row.Revoke);
    }

    async void OnRevokeAll(object? sender, RoutedEventArgs e)
    {
        if (!await ConfirmDialog.AskAsync((Window)TopLevel.GetTopLevel(this)!, _services.Vault, T("撤銷所有長期授權與限時允許？之後每次都會重新詢問，排程會停在核准視窗。"), T("全部撤銷"))) return;
        // 限時允許不必存檔，先撤銷，存檔失敗也不影響
        _services.Broker.RevokeAllGrants();
        if (_services.Vault.Data is { } data) Try(() => _services.Vault.Save(data with { Authorizations = [] }));
    }
}
