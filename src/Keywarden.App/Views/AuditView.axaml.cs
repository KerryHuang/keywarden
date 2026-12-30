using Avalonia.Controls;
using Avalonia.Interactivity;
using Keywarden.Core;
using Keywarden.Core.Broker;
using Keywarden.Core.Vault;

namespace Keywarden.App.Views;

public sealed class AuditRow(AuditRecord record, bool canAuthorize, IReadOnlyList<string> environments)
{
    public UseRequest Request => record.Request;
    public bool CanAuthorize => canAuthorize;
    public string Time => record.At.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
    public string Source => T("來源 {0}（自報）", Describe.Source(record.Source));
    public string Credential => Describe.Credential(Request, EnvironmentNames.Display(Request.Environment, environments));
    public string Command => Describe.Command(Request);
    public string Details => Describe.Details(Request);

    public string Result => record.Outcome switch
    {
        UseOutcome.Allowed => T("已允許一次"),
        UseOutcome.AllowedForHour => T("已允許 1 小時"),
        UseOutcome.UsedAuthorization => T("使用授權"),
        UseOutcome.Denied => T("已拒絕"),
        UseOutcome.TimedOut => T("逾時未回應"),
        _ => T("無法啟動"),
    } + (record.ExitCode is { } code ? T("，結束碼 {0}", code) : "");
}

static class Describe
{
    /// <summary>kw 固定自報「kw」，顯示時才翻譯；其他名稱照原樣。</summary>
    public static string Source(string source) => source == "kw" ? T("kw 命令列") : ApprovalWindow.Visible(source);
    /// <param name="environment">環境要顯示的名稱。</param>
    public static string Credential(UseRequest r, string environment) => string.Join(" / ", new[] { r.Name, environment, r.Account }.Where(t => t.Length > 0).Select(ApprovalWindow.Visible));
    public static string Variables(UseRequest r) => string.Join(T("、"), r.Variables.Select(v => $"{ApprovalWindow.Visible(v.Key)} ← {ApprovalWindow.FieldName(v.Value)}"));
    /// <summary>目錄、主機與變數；和帳密、指令合起來就是授權比對的全部內容。</summary>
    public static string Details(UseRequest r) => string.Join("\n", T("目錄 {0}", ApprovalWindow.Visible(r.WorkingDirectory)), T("主機 {0}", ApprovalWindow.Visible(r.Host)), T("變數 {0}", Variables(r)));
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
                r.Outcome is UseOutcome.Allowed or UseOutcome.AllowedForHour or UseOutcome.UsedAuthorization && data.CanAuthorize(r.Request) && !data.IsAuthorized(r.Request), data.EnvironmentNames)).ToList();
        }
        catch (Exception ex) when (UserError.TryDescribe(ex, out var text)) { StatusText.Text = text; }
        EmptyText.IsVisible = List.ItemCount == 0;
    }

    async void OnAuthorize(object? sender, RoutedEventArgs e)
    {
        var row = (AuditRow)((Control)sender!).DataContext!;
        var request = row.Request;
        var message = string.Join("\n", T("之後完全相同的要求不再詢問，直到你撤銷："), "", row.Credential, row.Command, row.Details, "",
            T("比對的是執行檔路徑與參數，不含檔案內容：腳本被改掉也會照樣放行。"), T("上鎖時也要能執行的話，請同時開啟「記住這台電腦」。"));
        if (!await ConfirmDialog.AskAsync((Window)TopLevel.GetTopLevel(this)!, _services.Vault, message, T("事先授權")) || _services.Vault.Data is not { } data) return;
        try
        {
            _services.Vault.Save(data.Authorize(request, _services.Time.GetUtcNow()));
            StatusText.Text = T("已授權，可在「授權」頁撤銷");
            Refresh();
        }
        catch (Exception ex) when (UserError.TryDescribe(ex, out var text)) { StatusText.Text = text; }
    }
}
