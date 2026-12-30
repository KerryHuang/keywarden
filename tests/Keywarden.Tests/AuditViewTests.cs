using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Keywarden.App.Broker;
using Keywarden.App.Views;
using Keywarden.Core.Broker;
using Keywarden.Core.Vault;

namespace Keywarden.Tests;

public sealed class AuditViewTests : IDisposable
{
    readonly AppFixture _a = new();
    public void Dispose() => _a.Dispose();

    UseRequest Use(int entry = 0, string arg = "run") =>
        UseRequest.For(_a.Vault.Data!.Entries[entry], "/bin/tool", [arg], "/w", new Dictionary<string, string> { ["P"] = "password" });

    async Task<VaultView> Open(params (UseRequest Use, UseOutcome Outcome)[] records)
    {
        foreach (var (use, outcome) in records)
        {
            _a.F.Time.Advance(TimeSpan.FromSeconds(1));
            await _a.Vault.AuditAsync(s => s.AppendAudit(new(_a.F.Time.GetUtcNow(), "Claude Code", use, outcome, outcome == UseOutcome.Allowed ? 0 : null)));
        }
        var v = _a.View<VaultView>();
        v.Tabs.SelectedIndex = 1;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        return v;
    }

    Task<VaultView> Unlocked() => _a.ShowUnlocked(_a.F.Entry("DB"), _a.F.Entry("DB", "PRD"));
    static List<AuditRow> Rows(VaultView v) => [.. v.Audit.List.ItemsSource!.Cast<AuditRow>()];
    static List<Button> Buttons(Control c, string content) => [.. c.GetVisualDescendants().OfType<Button>().Where(b => b.IsVisible && Equals(b.Content, content))];

    [AvaloniaFact]
    public async Task 紀錄新到舊顯示結果()
    {
        await Unlocked();
        var v = await Open((Use(), UseOutcome.Allowed), (Use(1), UseOutcome.Denied));
        var rows = Rows(v);
        Assert.Equal(["已拒絕", "已允許一次，結束碼 0"], rows.Select(r => r.Result));
        Assert.Equal(("DB / 正式 / app", "/bin/tool run", "來源 Claude Code（自報）"), (rows[0].Credential, rows[0].Command, rows[0].Source));
    }

    [AvaloniaFact]
    public async Task 開著紀錄頁時有新要求會更新()
    {
        await Unlocked();
        var v = await Open();
        Assert.True(v.Audit.EmptyText.IsVisible);
        await _a.Broker.HandleAsync(new RunCommand("DB/Staging", CommandRunnerTests.Tool, ["exit", "0"], _a.F.Dir.Root, new() { ["P"] = "password" }, CommandRunnerTests.Env, "測試"), _ => Task.CompletedTask, TestContext.Current.CancellationToken);
        await Ui.Until(() => Rows(v).Count == 1);
        Assert.False(v.Audit.EmptyText.IsVisible);
    }

    [AvaloniaFact]
    public async Task 允許過的紀錄可轉成事先授權()
    {
        await Unlocked();
        var v = await Open((Use(), UseOutcome.Allowed));
        Ui.Click(Assert.Single(Buttons(v.Audit, "事先授權")));
        var d = Ui.Dialog<ConfirmDialog>(_a.Window);
        Assert.Contains("/bin/tool run", d.MessageText.Text);
        Assert.Contains("內容", d.MessageText.Text);
        Assert.Contains("db.example", d.MessageText.Text);
        Assert.Contains("P ← 密碼", d.MessageText.Text);
        Ui.Click(d.CancelButton);
        Assert.Empty(_a.Vault.Data!.Authorizations);
        Ui.Click(Buttons(v.Audit, "事先授權")[0]);
        Ui.Click(Ui.Dialog<ConfirmDialog>(_a.Window).OkButton);
        await Ui.Until(() => _a.Vault.Data!.IsAuthorized(Use()));
        Assert.Empty(Buttons(v.Audit, "事先授權"));
    }

    [AvaloniaFact]
    public async Task 不能授權的紀錄不顯示授權按鈕()
    {
        await Unlocked();
        var (denied, strict, stale) = (Use(arg: "denied"), Use(1), Use(arg: "stale") with { Host = "old.example" });
        var v = await Open((denied, UseOutcome.Denied), (strict, UseOutcome.Allowed), (stale, UseOutcome.Allowed));
        Assert.Equal(3, Rows(v).Count);
        Assert.Empty(Buttons(v.Audit, "事先授權"));
    }

    [AvaloniaFact]
    public async Task 可撤銷單筆與全部()
    {
        await Unlocked();
        _a.Vault.Save(_a.Vault.Data!.Authorize(Use(arg: "a"), default).Authorize(Use(arg: "b"), default));
        _a.Approver.Answer = ApprovalAnswer.Hour;
        await _a.Broker.HandleAsync(new RunCommand("DB/Staging", CommandRunnerTests.Tool, ["exit", "0"], _a.F.Dir.Root, new() { ["P"] = "password" }, CommandRunnerTests.Env, "測試"), _ => Task.CompletedTask, TestContext.Current.CancellationToken);
        var v = _a.View<VaultView>();
        v.Tabs.SelectedIndex = 2;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        List<AuthorizationRow> rows() => [.. v.Authorizations.List.ItemsSource!.Cast<AuthorizationRow>()];
        Assert.Equal(["長期", "長期"], rows().Select(r => r.Period).Take(2));
        Assert.StartsWith("到 ", rows()[2].Period);
        Ui.Click(Buttons(v.Authorizations.List, "撤銷")[0]);
        Assert.Equal("b", Assert.Single(_a.Vault.Data!.Authorizations).Request.Arguments[0]);
        Assert.Equal(2, rows().Count);
        Ui.Click(v.Authorizations.RevokeAllButton);
        Ui.Click(Ui.Dialog<ConfirmDialog>(_a.Window).OkButton);
        await Ui.Until(() => rows().Count == 0);
        Assert.Empty(_a.Vault.Data!.Authorizations);
        Assert.Empty(_a.Broker.Grants);
        Assert.False(v.Authorizations.RevokeAllButton.IsEnabled);
    }
}
