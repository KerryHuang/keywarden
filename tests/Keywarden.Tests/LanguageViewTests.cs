using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keywarden.App;
using Keywarden.App.Broker;
using Keywarden.App.Views;
using Keywarden.Core;
using Keywarden.Core.Broker;
using Keywarden.Core.Vault;
using Theme = Keywarden.Core.Theme;

namespace Keywarden.Tests;

[Collection(LanguageCollection.Name)]
public sealed class LanguageViewTests : IDisposable
{
    readonly AppFixture _a = new();
    static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _a.Dispose();
        Lang.Use(Language.Chinese, CultureInfo.InvariantCulture);
        Application.Current!.RequestedThemeVariant = ThemeVariant.Default;
    }

    async Task<SettingsView> OpenSettings(params CredentialEntry[] entries)
    {
        var v = await _a.ShowUnlocked(entries);
        v.Tabs.SelectedIndex = 3;
        await Ui.Until(() => v.Settings.LanguageInput.IsEffectivelyVisible);
        return v.Settings;
    }

    static List<string?> Texts(Visual root) => [.. root.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text)];

    [AvaloniaFact]
    public async Task 選深色立即套用並保存()
    {
        var s = await OpenSettings();
        Assert.Equal(0, s.ThemeInput.SelectedIndex);
        s.ThemeInput.SelectedIndex = (int)Theme.Dark;
        Assert.Equal(ThemeVariant.Dark, Application.Current!.RequestedThemeVariant);
        Assert.Equal(Theme.Dark, new SettingsStore(_a.F.Dir["home/settings.json"]).Current.Theme);
        s.ThemeInput.SelectedIndex = (int)Theme.System;
        Assert.Equal(ThemeVariant.Default, Application.Current.RequestedThemeVariant);
    }

    [AvaloniaFact]
    public async Task 切換英文後仍解鎖且停在設定頁()
    {
        var s = await OpenSettings(_a.F.Entry());
        s.LanguageInput.SelectedIndex = (int)Language.English;
        await Ui.Until(() => _a.View<VaultView>().Settings != s);
        var v = _a.View<VaultView>();
        Assert.Equal((VaultState.Unlocked, 3), (_a.Vault.State, v.Tabs.SelectedIndex));
        Assert.Equal((int)Language.English, v.Settings.LanguageInput.SelectedIndex);
        Assert.Equal(Language.English, new SettingsStore(_a.F.Dir["home/settings.json"]).Current.Language);
        await Ui.Until(() => Texts(_a.Window).Contains("Settings"));
        for (var i = 0; i < 4; i++)
        {
            v.Tabs.SelectedIndex = i;
            Dispatcher.UIThread.RunJobs();
            // 「資料庫」是使用者輸入的名稱，「中文」是語言選項本身
            Assert.DoesNotContain(Texts(_a.Window), t => t is not (null or "資料庫" or "中文") && Sources.Chinese().IsMatch(t));
        }
    }

    [AvaloniaFact]
    public async Task 方向鍵可以切換外觀()
    {
        var s = await OpenSettings();
        s.ThemeInput.ContainerFromIndex(0)!.Focus();
        _a.Window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Theme.Light, _a.Vault.Settings.Theme);
    }

    [AvaloniaFact]
    public async Task 切換語言時等待中的核准視窗不受影響()
    {
        var s = await OpenSettings(_a.F.Entry("DB"));
        ApprovalWindow? window = null;
        _a.Approver.OnAsk = (request, cancel) => (window = new(request, _a.F.Time)).AskAsync(cancel);
        var sent = new List<ServerMessage>();
        var running = _a.Broker.HandleAsync(Command(), m => { sent.Add(m); return Task.CompletedTask; }, Ct);
        await Ui.Until(() => window?.IsVisible == true);
        s.LanguageInput.SelectedIndex = (int)Language.English;
        await Ui.Until(() => Lang.IsEnglish);
        Assert.True(window!.IsVisible);
        Assert.False(running.IsCompleted);
        Assert.Equal("要求使用帳密 - keywarden", window.Title);
        _a.F.Time.Advance(TimeSpan.FromSeconds(1.1));
        await Ui.Until(() => window.OnceButton.IsEnabled);
        Ui.Click(window.OnceButton);
        await Ui.Until(() => running.IsCompleted);
        Assert.Equal(new Exited(0), sent[^1]);
    }

    [AvaloniaFact]
    public async Task 中文介面的環境顯示中文()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry("DB", "Dev"));
        Assert.Equal(["正式", "測試", "開發"], Ui.Items(v.EnvironmentNav).Select(i => i.Text));
        Assert.Contains("開發", Texts(v.EntryList));
        Ui.Click(Ui.Nav(v.EnvironmentNav, "開發"));
        Assert.Single(v.EntryList.Items);
        Ui.Click(v.AddButton);
        var editor = Ui.Dialog<EntryEditor>(_a.Window);
        Assert.Equal(["正式", "測試", "開發"], editor.EnvironmentInput.Items.Cast<string>());
        Assert.Equal("開發", editor.EnvironmentInput.SelectedItem);
        editor.Close();
        var dev = v.Settings.EnvironmentList.Items.Cast<EnvironmentRow>().Single(r => r.Name == "Dev");
        Assert.Contains("開發", dev.Hint);
        Assert.False(new EnvironmentRow(new("UAT", "#000000", true), ["UAT"]).HasHint);
    }

    [AvaloniaFact]
    public async Task 核准視窗同時顯示中文與原名()
    {
        await _a.ShowUnlocked(_a.F.Entry("DB"));
        await _a.Broker.HandleAsync(Command() with { Source = "kw" }, _ => Task.CompletedTask, Ct);
        var w = new ApprovalWindow(Assert.Single(_a.Approver.Asked), _a.F.Time);
        Assert.Equal("DB / 測試（Staging） / app", w.CredentialText.Text);
        Assert.Equal("kw 命令列（自報，未驗證）", w.SourceText.Text);
        Lang.Use(Language.English, CultureInfo.InvariantCulture);
        w = new ApprovalWindow(_a.Approver.Asked[0], _a.F.Time);
        Assert.Equal("DB / Staging / app", w.CredentialText.Text);
        Assert.Equal("kw command line (self-reported, not verified)", w.SourceText.Text);
    }

    [AvaloniaTheory, InlineData(Language.Chinese), InlineData(Language.English)]
    public async Task 兩種語言下都能用原名執行(Language language)
    {
        Lang.Use(language, CultureInfo.InvariantCulture);
        await _a.ShowUnlocked(_a.F.Entry("DB", "Dev"));
        _a.Approver.Answer = ApprovalAnswer.Once;
        ServerMessage? last = null;
        await _a.Broker.HandleAsync(Command("DB/Dev"), m => { last = m; return Task.CompletedTask; }, Ct);
        Assert.Equal(new Exited(0), last);
    }

    [AvaloniaFact]
    public async Task 舊授權在切換語言後仍有效()
    {
        await _a.ShowUnlocked(_a.F.Entry("DB"));
        await _a.Broker.HandleAsync(Command(), _ => Task.CompletedTask, Ct);
        _a.Vault.Save(_a.Vault.Data!.Authorize(_a.Approver.Asked[0].Use, default));
        _a.Vault.UpdateSettings(_a.Vault.Settings with { Language = Language.English });
        ServerMessage? last = null;
        await _a.Broker.HandleAsync(Command(), m => { last = m; return Task.CompletedTask; }, Ct);
        Assert.Equal(new Exited(0), last);
        Assert.Single(_a.Approver.Asked);
    }

    [AvaloniaFact]
    public void 系統匣文字跟著語言()
    {
        var tray = new TrayMenu(() => { }, () => { }, () => { }, () => { });
        static string[] Headers(TrayMenu t) => [.. t.Menu.Items.OfType<NativeMenuItem>().Where(i => i is not NativeMenuItemSeparator && i.IsVisible).Select(i => i.Header!)];
        Assert.Equal(["開啟", "上鎖", "結束"], Headers(tray));
        Lang.Use(Language.English, CultureInfo.InvariantCulture);
        tray.Refresh();
        Assert.Equal(["Open", "Lock", "Quit"], Headers(tray));
    }

    RunCommand Command(string credential = "DB/Staging") =>
        new(credential, CommandRunnerTests.Tool, ["exit", "0"], _a.F.Dir.Root, new() { ["P"] = "password" }, CommandRunnerTests.Env, "測試");
}
