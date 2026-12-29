using Avalonia.Controls;
using Avalonia.Interactivity;
using Keywarden.Core.Broker;
using Keywarden.Core.Vault;

namespace Keywarden.App.Views;

public sealed class AuditRow(AuditRecord record, bool canAuthorize)
{
    public UseRequest Request => record.Request;
    public bool CanAuthorize => canAuthorize;
    public string Time => record.At.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
    public string Source => ApprovalWindow.Visible(record.Source);
    public string Credential => Describe.Credential(Request);
    public string Command => Describe.Command(Request);
    public string Details => Describe.Details(Request);

    public string Result => record.Outcome switch
    {
        UseOutcome.Allowed => "允許一次",
        UseOutcome.AllowedForHour => "允許 1 小時",
        UseOutcome.UsedAuthorization => "使用授權",
        UseOutcome.Denied => "拒絕",
        UseOutcome.TimedOut => "逾時未回應",
        _ => "無法啟動",
    } + (record.ExitCode is { } code ? $"，結束碼 {code}" : "");
}

static class Describe
{
    public static string Credential(UseRequest r) => string.Join(" / ", new[] { r.Name, r.Environment, r.Account }.Where(t => t.Length > 0).Select(ApprovalWindow.Visible));
    public static string Variables(UseRequest r) => string.Join("、", r.Variables.Select(v => $"{ApprovalWindow.Visible(v.Key)} ← {ApprovalWindow.FieldName(v.Value)}"));
    /// <summary>目錄、主機與變數；和帳密、指令合起來就是授權比對的全部內容。</summary>
    public static string Details(UseRequest r) => $"目錄 {ApprovalWindow.Visible(r.WorkingDirectory)}\n主機 {ApprovalWindow.Visible(r.Host)}\n變數 {Variables(r)}";
    public static string Command(UseRequest r) => string.Join(" ", r.Arguments.Prepend(r.Executable).Select(ApprovalWindow.Argument));
}

public sealed partial class AuditView : UserControl
{
    readonly Services _services;

    public AuditView(Services services)
    {
        _services = services;
        InitializeComponent();
        AttachedToVisualTree += (_, _) => { services.Broker.Changed += Refresh; Refresh(); };
        DetachedFromVisualTree += (_, _) => services.Broker.Changed -= Refresh;
    }

    void Refresh()
    {
        if (_services.Vault.Data is not { } data) return;
        try
        {
            List.ItemsSource = _services.Vault.ReadAudit().Reverse().Select(r => new AuditRow(r,
                r.Outcome is UseOutcome.Allowed or UseOutcome.AllowedForHour or UseOutcome.UsedAuthorization && data.CanAuthorize(r.Request) && !data.IsAuthorized(r.Request))).ToList();
        }
        catch (Exception ex) when (UserError.TryDescribe(ex, out var text)) { StatusText.Text = text; }
        EmptyText.IsVisible = List.ItemCount == 0;
    }

    async void OnAuthorize(object? sender, RoutedEventArgs e)
    {
        var request = ((AuditRow)((Control)sender!).DataContext!).Request;
        var message = $"之後完全相同的要求不再詢問，直到你撤銷：\n\n{Describe.Credential(request)}\n{Describe.Command(request)}\n{Describe.Details(request)}\n\n"
            + "比對的是執行檔路徑與參數，不含檔案內容：腳本被改掉也會照樣放行。\n上鎖時也要能執行的話，請同時開啟「記住這台電腦」。";
        if (!await ConfirmDialog.AskAsync((Window)TopLevel.GetTopLevel(this)!, _services.Vault, message, "事先授權") || _services.Vault.Data is not { } data) return;
        try
        {
            _services.Vault.Save(data.Authorize(request, _services.Time.GetUtcNow()));
            StatusText.Text = "已授權，可在「授權」頁撤銷";
            Refresh();
        }
        catch (Exception ex) when (UserError.TryDescribe(ex, out var text)) { StatusText.Text = text; }
    }
}
