using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Keywarden.App;
using Keywarden.App.Broker;
using Keywarden.App.Views;
using Keywarden.Core.Broker;
using Keywarden.Core.Update;

namespace Keywarden.Tests;

public sealed class UpdateServiceTests : IDisposable
{
    readonly AppFixture _a = new();
    UpdateService U => _a.Updates;
    public void Dispose() => _a.Dispose();

    async Task<VaultView> OpenReady()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry("DB"));
        Assert.IsType<Ready>(await U.CheckAsync());
        await Ui.Until(() => v.Update.InstallButton.IsEffectivelyVisible);
        return v;
    }

    async Task Refused(VaultView v, string reason)
    {
        Ui.Click(v.Update.InstallButton);
        await Ui.Until(() => v.Update.MessageText.Text?.Contains(reason) == true);
        Assert.Equal((0, 0), (_a.Installed.Count, _a.Exits));
        Assert.True(_a.Window.IsEnabled);
    }

    /// <summary>已恢復接受 kw 的要求。</summary>
    async Task AssertAccepting()
    {
        ServerMessage? reply = null;
        await _a.Broker.HandleAsync(new ListCredentials(null), m => { reply = m; return Task.CompletedTask; }, TestContext.Current.CancellationToken);
        Assert.IsType<CredentialList>(reply);
    }

    [AvaloniaFact]
    public async Task 備妥後顯示更新列與系統匣項目()
    {
        var v = await _a.ShowUnlocked();
        Assert.False(v.Update.IsVisible);
        var tray = new TrayMenu(() => { }, () => { }, () => { }, () => { });
        NativeMenuItem Item() => tray.Menu.Items.OfType<NativeMenuItem>().First();
        tray.Update(U.Ready);
        Assert.False(Item().IsVisible);
        await U.CheckAsync();
        tray.Update(U.Ready);
        Assert.True(Item().IsVisible);
        Assert.Contains("0.3.0", Item().Header);
        await Ui.Until(() => v.Update.IsVisible);
        Assert.Contains("新版 0.3.0 已備妥", v.Update.MessageText.Text);
        _a.Vault.Lock();
        Assert.True(_a.View<UnlockView>().Update.IsVisible);
        Assert.Empty(_a.Installed);
    }

    [AvaloniaFact]
    public async Task 按下更新後啟動安裝並結束程式()
    {
        var v = await OpenReady();
        Ui.Click(v.Update.InstallButton);
        await Ui.Until(() => _a.Exits == 1);
        Assert.Equal(U.Ready!.Path, Assert.Single(_a.Installed));
        Assert.False(_a.Window.IsEnabled);
        Assert.Null(await U.InstallAsync());
        Assert.Single(_a.Installed);
    }

    [AvaloniaFact]
    public async Task 有程式執行中時說明原因且不安裝()
    {
        var v = await OpenReady();
        var answer = new TaskCompletionSource<ApprovalAnswer>();
        _a.Approver.OnAsk = (_, _) => answer.Task;
        var running = _a.Broker.HandleAsync(new RunCommand("DB/Staging", CommandRunnerTests.Tool, ["exit", "0"], _a.F.Dir.Root, new() { ["P"] = "password" }, CommandRunnerTests.Env, "測試"),
            _ => Task.CompletedTask, TestContext.Current.CancellationToken);
        await Ui.Until(() => _a.Approver.Asked.Count == 1);
        await Refused(v, "有程式正在使用帳密");
        answer.SetResult(ApprovalAnswer.Deny);
        await running;
        Ui.Click(v.Update.InstallButton);
        await Ui.Until(() => _a.Exits == 1);
    }

    [AvaloniaFact]
    public async Task 編輯中不安裝()
    {
        var v = await OpenReady();
        Ui.Click(v.AddButton);
        var editor = Ui.Dialog<EntryEditor>(_a.Window);
        await Refused(v, "還沒完成的視窗");
        editor.Close();
        v.Tabs.SelectedIndex = 3;
        ((EnvironmentRow)v.Settings.EnvironmentList.Items[0]!).Name = "改名中";
        await Refused(v, "還沒儲存的環境");
        v.Settings.Refresh();
        Ui.Click(v.Update.InstallButton);
        await Ui.Until(() => _a.Exits == 1);
    }

    [AvaloniaFact]
    public async Task 安裝檔被換掉時不安裝()
    {
        var v = await OpenReady();
        File.WriteAllText(U.Ready!.Path, "evil");
        await Refused(v, "安裝檔已變更");
        Assert.Null(U.Ready);
        Assert.False(v.Update.InstallButton.IsEffectivelyVisible);
        await AssertAccepting();
    }

    [AvaloniaFact]
    public async Task 啟動安裝失敗時恢復接受要求()
    {
        var v = await OpenReady();
        _a.InstallerStarts = false;
        Ui.Click(v.Update.InstallButton);
        await Ui.Until(() => v.Update.MessageText.Text?.Contains("無法啟動安裝程式") == true);
        Assert.Equal(0, _a.Exits);
        Assert.True(_a.Window.IsEnabled);
        await AssertAccepting();
    }

    [AvaloniaFact]
    public async Task 手動檢查顯示已是最新版或失敗原因()
    {
        var v = await _a.ShowUnlocked();
        v.Tabs.SelectedIndex = 3;
        await Ui.Until(() => v.Settings.CheckUpdateButton.IsEffectivelyVisible);
        Assert.Contains("0.2.0", v.Settings.VersionText.Text);
        _a.Hub.Tag = "v0.2.0";
        Ui.Click(v.Settings.CheckUpdateButton);
        await Ui.Until(() => v.Settings.UpdateText.Text?.Contains("已是最新版") == true);
        _a.Hub.Offline = true;
        Ui.Click(v.Settings.CheckUpdateButton);
        await Ui.Until(() => v.Settings.UpdateText.Text?.Contains("無法連線到 GitHub") == true);
    }

    [AvaloniaTheory, InlineData(false, "50%"), InlineData(true, "2 MB")]
    public async Task 下載時設定頁顯示進度(bool noLength, string shown)
    {
        var half = new TaskCompletionSource();
        (_a.Hub.Installer, _a.Hub.NoLength, _a.Hub.Half) = (new byte[4 << 20], noLength, half.Task);
        var v = await _a.ShowUnlocked();
        v.Tabs.SelectedIndex = 3;
        await Ui.Until(() => v.Settings.CheckUpdateButton.IsEffectivelyVisible);
        Ui.Click(v.Settings.CheckUpdateButton);
        await Ui.Until(() => v.Settings.UpdateText.Text == $"正在下載新版… {shown}");
        half.SetResult();
        await Ui.Until(() => v.Settings.UpdateText.Text?.Contains("已備妥") == true);
        Assert.Null(U.Progress);
    }

    [AvaloniaTheory, InlineData(true), InlineData(false)]
    public async Task 背景下載途中打開設定頁看得到進度與結果(bool succeeds)
    {
        var half = new TaskCompletionSource();
        (_a.Hub.Installer, _a.Hub.Half) = (new byte[1000], half.Task);
        var v = await _a.ShowUnlocked();
        _a.F.Time.Advance(TimeSpan.FromMinutes(1));
        await Ui.Until(() => U.Progress?.Received == 500);
        v.Tabs.SelectedIndex = 3;
        await Ui.Until(() => v.Settings.UpdateText.Text == "正在下載新版… 50%");
        if (succeeds) half.SetResult(); else half.SetException(new IOException("reset"));
        await Ui.Until(() => v.Settings.UpdateText.Text?.Contains(succeeds ? "已備妥" : "下載沒有完成") == true);
        Assert.Null(U.Progress);
    }

    [AvaloniaFact]
    public async Task 已有備妥的版本時再下載失敗不會說成備妥()
    {
        var v = await OpenReady();
        v.Tabs.SelectedIndex = 3;
        await Ui.Until(() => v.Settings.CheckUpdateButton.IsEffectivelyVisible);
        var half = new TaskCompletionSource();
        (_a.Hub.Tag, _a.Hub.Name, _a.Hub.Half) = ("v0.4.0", "keywarden-0.4.0" + FakeGitHub.Suffix, half.Task);
        var check = U.CheckAsync();
        await Ui.Until(() => v.Settings.UpdateText.Text?.Contains("正在下載") == true);
        half.SetException(new IOException("reset"));
        await Ui.Until(() => check.IsCompleted);
        Assert.Contains("下載沒有完成", v.Settings.UpdateText.Text);
    }

    [AvaloniaFact]
    public async Task 背景檢查失敗不顯示且之後會再查()
    {
        var v = await _a.ShowUnlocked();
        _a.Hub.Offline = true;
        _a.F.Time.Advance(TimeSpan.FromMinutes(1));
        await Ui.Until(() => _a.Hub.Requests.Count == 1 && !U.Checking);
        Assert.False(v.Update.IsVisible);
        Assert.True(string.IsNullOrEmpty(v.Settings.UpdateText.Text));
        _a.Hub.Offline = false;
        _a.F.Time.Advance(TimeSpan.FromHours(5));
        Assert.Single(_a.Hub.Requests);
        _a.F.Time.Advance(TimeSpan.FromHours(1));
        await Ui.Until(() => U.Ready is not null);
    }

    [AvaloniaFact]
    public async Task 非安裝位置不連網()
    {
        Assert.Null(UpdateInstaller.ForCurrentInstall(_a.F.Dir.Root));
        using var hub = new FakeGitHub();
        using var updates = new UpdateService(new(new(hub), _a.F.Dir["u"], new(0, 2, 0), ""), null, _a.Broker, new(0, 2, 0), _a.F.Time);
        _a.F.Time.Advance(TimeSpan.FromHours(7));
        Assert.Empty(hub.Requests);
        _a.Services = _a.Services with { Updates = updates };
        var v = await _a.ShowUnlocked();
        v.Tabs.SelectedIndex = 3;
        await Ui.Until(() => v.Settings.VersionText.IsEffectivelyVisible);
        Assert.False(v.Settings.CheckUpdateButton.IsVisible);
        Assert.Contains("不是從安裝位置執行", v.Settings.UpdateText.Text);
    }

    [Fact]
    public void 安裝版才能更新()
    {
        if (OperatingSystem.IsWindows())
        {
            _a.F.Dir.Write("app/unins000.exe", "");
            Assert.Equal("-win-x64-setup.exe", UpdateInstaller.ForCurrentInstall(_a.F.Dir["app"] + "\\")!.Suffix);
        }
        Assert.Equal("/Applications/Keywarden.app", UpdateInstaller.AppBundle("/Applications/Keywarden.app/Contents/MacOS"));
        Assert.Null(UpdateInstaller.AppBundle("/tmp/out"));
    }

    [Theory, InlineData("--updated=0.2.0", "已更新到 0.2.0"), InlineData("--updated=0.3.0", "更新沒有成功"), InlineData("--update-failed", "更新沒有成功"), InlineData("--hidden", null)]
    public void 重開後說明更新結果(string arg, string? expected)
    {
        var text = UpdateService.Describe([arg], new(0, 2, 0));
        if (expected is null) Assert.Null(text); else Assert.Contains(expected, text);
    }

    [Fact]
    public void 啟動時清掉換下來的舊檔()
    {
        _a.F.Dir.Write("app/old-20261230090000/kw.exe", "");
        _a.F.Dir.Write("app/old-20261230100000/kw.exe", "");
        _a.F.Dir.Write("app/old-20261230100000/unfinished", ""); // 安裝沒有完成，可能是唯一的一份
        _a.F.Dir.Write("app/old-notes/mine.txt", "");
        _a.F.Dir.Write("app/kw.exe", "");
        UpdateInstaller.RemoveOld(_a.F.Dir["app"]);
        Assert.Equal(["kw.exe", "old-20261230100000", "old-notes"], Directory.GetFileSystemEntries(_a.F.Dir["app"]).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal));
    }

    /// <summary>由 scripts/test-*-update 與 test-windows-installer 在準備好的環境執行，平常略過。</summary>
    [Fact]
    public void 以真實安裝檔開始更新()
    {
        var (file, app) = (Environment.GetEnvironmentVariable("KEYWARDEN_UPDATE_FILE"), Environment.GetEnvironmentVariable("KEYWARDEN_UPDATE_APP"));
        if (file is null || app is null) Assert.Skip("沒有指定安裝檔");
        Assert.True(UpdateInstaller.ForCurrentInstall(app)!.Start(file));
    }
}
