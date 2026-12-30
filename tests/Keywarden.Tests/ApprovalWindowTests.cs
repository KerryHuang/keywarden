using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Keywarden.App.Broker;
using Keywarden.App.Views;
using Keywarden.Core.Broker;
using Microsoft.Extensions.Time.Testing;

namespace Keywarden.Tests;

public sealed class ApprovalWindowTests
{
    readonly FakeTimeProvider _time = new();
    static CancellationToken Ct => TestContext.Current.CancellationToken;

    static ApprovalRequest Request(bool canRemember = true, params string[] args) => new("Claude Code", UseRequest.For(
        new("abc234", "資料庫", "Staging", "db-stg.example", "app_reader", "zzsecret", "", default), "/usr/bin/dotnet", args, "/work/demo",
        new Dictionary<string, string> { ["DB_USER"] = "account", ["DB_PASSWORD"] = "password" }), canRemember, ["PRD", "Staging", "Dev"]);

    (ApprovalWindow, Task<ApprovalAnswer>) Open(ApprovalRequest? request = null, CancellationToken cancel = default)
    {
        var w = new ApprovalWindow(request ?? Request(), _time);
        var answer = w.AskAsync(cancel);
        Dispatcher.UIThread.RunJobs();
        return (w, answer);
    }

    void Wait(double seconds) { _time.Advance(TimeSpan.FromSeconds(seconds)); Dispatcher.UIThread.RunJobs(); }

    [AvaloniaFact]
    public async Task 預設焦點在拒絕且1秒後才能允許()
    {
        var (w, answer) = Open();
        Assert.True(w.DenyButton.IsFocused);
        Wait(0.9);
        Assert.False(w.OnceButton.IsEnabled || w.HourButton.IsEnabled);
        Wait(0.2);
        Assert.True(w.OnceButton.IsEnabled && w.HourButton.IsEnabled && w.DenyButton.IsFocused);
        Ui.Click(w.HourButton);
        Assert.Equal(ApprovalAnswer.Hour, await answer.WaitAsync(TimeSpan.FromSeconds(3), Ct));
        Assert.False(w.IsVisible);
    }

    [AvaloniaFact]
    public async Task 打字中的Enter與Esc都是拒絕()
    {
        var (w, answer) = Open();
        w.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.Equal(ApprovalAnswer.Deny, await answer.WaitAsync(TimeSpan.FromSeconds(3), Ct));
        (w, answer) = Open();
        w.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.Equal(ApprovalAnswer.Deny, await answer.WaitAsync(TimeSpan.FromSeconds(3), Ct));
    }

    [AvaloniaFact]
    public async Task 兩分鐘未回應視為逾時()
    {
        var (w, answer) = Open();
        Wait(119);
        Assert.False(answer.IsCompleted);
        Wait(2);
        Assert.Equal(ApprovalAnswer.TimedOut, await answer.WaitAsync(TimeSpan.FromSeconds(3), Ct));
        Assert.False(w.IsVisible);
    }

    [AvaloniaFact]
    public async Task 呼叫端中斷時關閉視窗()
    {
        using var stop = new CancellationTokenSource();
        var (w, answer) = Open(cancel: stop.Token);
        stop.Cancel();
        await Ui.Until(() => !w.IsVisible);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => answer.WaitAsync(TimeSpan.FromSeconds(3), Ct));
    }

    [AvaloniaFact]
    public void 顯示完整內容但不含密碼()
    {
        var (w, _) = Open(Request(true, "run", "a b", "", "x\ny"));
        Assert.Contains("Claude Code", w.SourceText.Text);
        Assert.Contains("未驗證", w.SourceText.Text);
        Assert.Equal("資料庫 / 測試（Staging） / app_reader", w.CredentialText.Text);
        Assert.Equal(("db-stg.example", "/usr/bin/dotnet", "/work/demo"), (w.HostText.Text, w.ExecutableText.Text, w.DirectoryText.Text));
        Assert.Equal("run \"a b\" \"\" x⟨U+000A⟩y", w.ArgumentsText.Text);
        Assert.Contains("DB_PASSWORD ← 密碼", w.VariablesText.Text);
        Assert.Contains("DB_USER ← 帳號", w.VariablesText.Text);
        Assert.True(w.HourButton.IsVisible);
        w.Close();
    }

    [AvaloniaFact]
    public void 每次都要核准時沒有一小時按鈕() { var (w, _) = Open(Request(false)); Assert.False(w.HourButton.IsVisible); w.Close(); }

    [Theory]
    [InlineData("a\u202Eb", "a⟨U+202E⟩b")]
    [InlineData("a\u200Bb\u00A0c\td", "a⟨U+200B⟩b⟨U+00A0⟩c⟨U+0009⟩d")]
    [InlineData("a\u2028\u001B[0m", "a⟨U+2028⟩⟨U+001B⟩[0m")]
    [InlineData("中文 ok 😀", "中文 ok 😀")]
    public void 特殊字元顯示為跳脫字元(string text, string expected) => Assert.Equal(expected, ApprovalWindow.Visible(text));
}
