using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Keywarden.App;
using Keywarden.App.Views;
using Keywarden.Core.Keys;

namespace Keywarden.Tests;

/// <summary>解鎖畫面、設定頁與主視窗的 Hello 流程。</summary>
public sealed class HelloViewTests : IDisposable
{
    const string Password = VaultFixture.Password;
    readonly AppFixture _a = new();
    FakeUserKey Key => _a.F.UserKey;
    VaultController Vault => _a.Vault;
    public void Dispose() => _a.Dispose();

    async Task<UnlockView> ShowLocked()
    {
        await _a.F.LockedWithHello(_a.F.Entry());
        _a.Show();
        return _a.View<UnlockView>();
    }

    async Task<SettingsView> OpenSettings()
    {
        _a.F.CreateFile(_a.F.Entry());
        await Vault.UnlockAsync(Password);
        return await ShowSettings();
    }

    async Task<SettingsView> ShowSettings()
    {
        _a.Show();
        var v = _a.View<VaultView>();
        v.Tabs.SelectedIndex = 3;
        await Ui.Until(() => v.Settings.HelloButton.IsEffectivelyVisible && v.Settings.HelloText.Text?.Length > 0);
        return v.Settings;
    }

    static async Task Settle() { for (var i = 0; i < 10; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10, TestContext.Current.CancellationToken); } }

    [AvaloniaFact]
    public async Task 顯示解鎖按鈕但不自己驗證()
    {
        var v = await ShowLocked();
        await Settle();
        Assert.Contains(UserKeys.Name, v.SubmitButton.Content as string);
        Assert.False(v.PasswordInput.IsEffectivelyVisible);
        Assert.Equal((0, VaultState.Locked), (Key.Prompts, Vault.State));
        Ui.Click(v.SubmitButton);
        await Ui.Until(() => _a.Window.Content is VaultView);
        Assert.Equal(1, Key.Prompts);
    }

    [AvaloniaFact]
    public async Task 使用者打開主視窗時自動驗證但自動上鎖時不驗證()
    {
        await ShowLocked();
        _a.Window.PromptUnlock();
        await Ui.Until(() => _a.Window.Content is VaultView);
        _a.Window.PromptUnlock(); // 已解鎖時不做事
        Vault.Lock();
        await Settle();
        Assert.Equal((1, VaultState.Locked), (Key.Prompts, Vault.State));
    }

    [AvaloniaFact]
    public async Task 取消後可再試或改用主密碼()
    {
        var v = await ShowLocked();
        Key.Fail = UserKeyError.Canceled;
        _a.Window.PromptUnlock();
        await Ui.Until(() => v.ErrorText.IsVisible);
        Assert.Contains("改用主密碼", v.ErrorText.Text);
        Assert.True(v.SubmitButton.IsEffectivelyEnabled);
        Key.Fail = null;
        _a.Window.PromptUnlock(); // 重新打開主視窗會再跳一次
        await Ui.Until(() => _a.Window.Content is VaultView);
        Vault.Lock();
        v = _a.View<UnlockView>();
        Ui.Click(v.UsePasswordButton);
        v.PasswordInput.Text = Password;
        Ui.Click(v.SubmitButton);
        await Ui.Until(() => _a.Window.Content is VaultView);
    }

    [AvaloniaFact]
    public async Task 驗證視窗開著時仍可改用主密碼()
    {
        var v = await ShowLocked();
        Key.Hold();
        Ui.Click(v.SubmitButton);
        await Ui.Until(() => Key.Prompts == 1);
        Assert.False(v.SubmitButton.IsEffectivelyEnabled);
        Ui.Click(v.UsePasswordButton);
        Assert.True(v.SubmitButton.IsEffectivelyEnabled);
        v.PasswordInput.Text = Password;
        Ui.Click(v.SubmitButton);
        await Ui.Until(() => _a.Window.Content is VaultView);
        await Settle();
        Assert.Equal(VaultState.Unlocked, Vault.State);
    }

    [AvaloniaFact]
    public async Task 作廢的驗證視窗還開著時說明並在關閉後重新驗證()
    {
        await ShowLocked();
        var close = Key.Hold(false);
        _a.Window.PromptUnlock();
        await Ui.Until(() => Key.Prompts == 1);
        Vault.Lock();
        var v = _a.View<UnlockView>();
        _a.Window.PromptUnlock();
        // 前一次仍佔著畫面的按鈕時，再按一次
        await Ui.Until(() => v.ErrorText.Text?.Contains("請先關閉") == true);
        Assert.Equal((1, VaultState.Locked), (Key.Prompts, Vault.State));
        Key.OnPrompt = null;
        close();
        await Ui.Until(() => _a.Window.Content is VaultView);
        Assert.Equal(2, Key.Prompts);
    }

    [AvaloniaFact]
    public async Task 驗證作廢時不必再按就說明且關閉後清掉()
    {
        await ShowLocked();
        var close = Key.Hold(false);
        _a.Window.PromptUnlock();
        await Ui.Until(() => Key.Prompts == 1);
        Vault.Lock();
        var v = _a.View<UnlockView>();
        Assert.Contains("請先關閉", v.ErrorText.Text);
        close();
        await Ui.Until(() => v.SubmitButton.IsEnabled && string.IsNullOrEmpty(v.ErrorText.Text));
        Assert.Equal((1, VaultState.Locked), (Key.Prompts, Vault.State));
    }

    [AvaloniaFact]
    public async Task 要求中斷使驗證作廢時說明()
    {
        await ShowLocked();
        var close = Key.Hold(false);
        var approver = new Keywarden.App.Broker.UiApprover(Vault, _a.Window.ShowNotice, _a.F.Time, () => false);
        using var gone = new CancellationTokenSource();
        var request = approver.RequestUnlockAsync(null, gone.Token);
        await Ui.Until(() => Key.Prompts == 1);
        await Task.Run(gone.Cancel, TestContext.Current.CancellationToken);
        await Ui.Until(() => _a.View<UnlockView>().ErrorText.Text?.Contains("請先關閉") == true);
        close();
        await Ui.Until(() => string.IsNullOrEmpty(_a.View<UnlockView>().ErrorText.Text));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
    }

    [AvaloniaFact]
    public async Task 已改用主密碼時打開主視窗不再跳驗證()
    {
        var v = await ShowLocked();
        Ui.Click(v.UsePasswordButton);
        v.PasswordInput.Text = "輸入到一半";
        _a.Window.PromptUnlock();
        await Settle();
        Assert.Equal((0, "輸入到一半"), (Key.Prompts, v.PasswordInput.Text));
    }

    [AvaloniaFact]
    public async Task 暫時不能用時說明原因並留在畫面()
    {
        var v = await ShowLocked();
        Key.Fail = UserKeyError.Unavailable;
        Ui.Click(v.SubmitButton);
        await Ui.Until(() => v.ErrorText.IsVisible);
        Assert.Contains("現在不能使用", v.ErrorText.Text);
        Assert.True(v.UsePasswordButton.IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public async Task 程式的要求發現失效時畫面也會切到主密碼()
    {
        var v = await ShowLocked();
        Key.Hardware = null;
        await Vault.UnlockWithHelloAsync(false, TestContext.Current.CancellationToken);
        await Ui.Until(() => v.PasswordInput.IsEffectivelyVisible);
        Assert.Contains("已失效", v.ErrorText.Text);
    }

    [AvaloniaFact]
    public async Task 失效後用主密碼解鎖會直接重新設定()
    {
        var v = await ShowLocked();
        Key.Hardware = null;
        Ui.Click(v.SubmitButton);
        await Ui.Until(() => v.PasswordInput.IsEffectivelyVisible);
        v.PasswordInput.Text = Password;
        Ui.Click(v.SubmitButton);
        await Ui.Until(() => _a.Window.Content is VaultView u && u.StatusText.Text?.Contains("已開啟") == true);
        Assert.True(Vault.HelloEnabled);
    }

    [AvaloniaFact]
    public async Task 重新設定時取消會說明已關閉()
    {
        var v = await ShowLocked();
        Key.Hardware = null;
        Ui.Click(v.SubmitButton);
        await Ui.Until(() => v.PasswordInput.IsEffectivelyVisible);
        Key.Fail = UserKeyError.Canceled;
        v.PasswordInput.Text = Password;
        Ui.Click(v.SubmitButton);
        await Ui.Until(() => _a.Window.Content is VaultView u && u.StatusText.Text?.Contains("沒有開啟") == true);
        Assert.False(Vault.HelloEnabled);
    }

    [AvaloniaFact]
    public async Task 升級時要按按鈕才開始()
    {
        _a.F.CreateLegacy(_a.F.Entry());
        _a.Show();
        var v = _a.View<UnlockView>();
        await Ui.Until(() => v.SubmitButton.Content as string == $"改用 {UserKeys.Name} 解鎖");
        _a.Window.PromptUnlock();
        await Settle();
        Assert.Equal(0, Key.Prompts);
        Ui.Click(v.SubmitButton);
        await Ui.Until(() => _a.Window.Content is VaultView && _a.F.Keys.Key is null);
    }

    [AvaloniaFact]
    public async Task 沒有Hello的舊設定按一下解鎖並提醒主密碼()
    {
        _a.F.CreateLegacy(_a.F.Entry());
        Key.KeyStatus = UserKeyStatus.None;
        _a.Show();
        var v = _a.View<UnlockView>();
        await Ui.Until(() => v.Message.Text?.Contains("記得主密碼") == true);
        Ui.Click(v.SubmitButton);
        await Ui.Until(() => _a.Window.Content is VaultView);
    }

    [AvaloniaTheory, InlineData(true), InlineData(false)]
    public async Task 舊設定用主密碼解鎖後提議設定(bool accept)
    {
        _a.F.CreateLegacy(_a.F.Entry());
        _a.Show();
        var v = _a.View<UnlockView>();
        await Ui.Until(() => v.UsePasswordButton.IsEffectivelyVisible);
        Ui.Click(v.UsePasswordButton);
        v.PasswordInput.Text = Password;
        Ui.Click(v.SubmitButton);
        await Ui.Until(() => _a.Window.OwnedWindows.Count == 1);
        var ask = Ui.Dialog<ConfirmDialog>(_a.Window);
        Assert.Contains(UserKeys.Name, ask.MessageText.Text);
        Ui.Click(accept ? ask.OkButton : ask.CancelButton);
        if (accept) await Ui.Until(() => Vault.HelloEnabled); else await Settle();
        Assert.Equal((accept, null), (Vault.HelloEnabled, _a.F.Keys.Key));
    }

    [AvaloniaFact]
    public async Task 設定頁可開啟與關閉()
    {
        var s = await OpenSettings();
        await Ui.Until(() => s.HelloButton.IsEffectivelyEnabled);
        Ui.Click(s.HelloButton);
        await Ui.Until(() => s.StatusText.Text?.Contains("已開啟") == true && s.HelloButton.IsEffectivelyEnabled);
        Assert.True(Vault.HelloEnabled);
        Ui.Click(s.HelloButton);
        await Ui.Until(() => s.StatusText.Text?.Contains("已關閉") == true);
        Assert.False(Vault.HelloEnabled);
    }

    [AvaloniaFact]
    public async Task 設定途中不能重複按且取消後維持關閉()
    {
        var s = await OpenSettings();
        await Ui.Until(() => s.HelloButton.IsEffectivelyEnabled);
        var release = Key.Hold();
        Ui.Click(s.HelloButton);
        await Ui.Until(() => Key.Prompts == 1);
        Assert.False(s.HelloButton.IsEffectivelyEnabled);
        Key.Fail = UserKeyError.Canceled;
        release();
        await Ui.Until(() => s.StatusText.Text?.Contains("沒有開啟") == true && s.HelloButton.IsEffectivelyEnabled);
        Assert.False(Vault.HelloEnabled);
    }

    [AvaloniaTheory, InlineData(UserKeyStatus.None, "系統設定"), InlineData(UserKeyStatus.Unavailable, "現在不能使用")]
    public async Task 不能用時不能開啟並說明(UserKeyStatus status, string reason)
    {
        Key.KeyStatus = status;
        var s = await OpenSettings();
        await Ui.Until(() => s.HelloText.Text?.Contains(reason) == true);
        Assert.False(s.HelloButton.IsEffectivelyEnabled);
        Assert.False(s.ForgetButton.IsVisible);
    }

    [AvaloniaFact]
    public async Task 舊金鑰沒刪掉時設定頁說明且可單獨刪除()
    {
        _a.F.CreateLegacy(_a.F.Entry());
        _a.F.Keys.FailDelete = true;
        Assert.Equal(HelloResult.Unlocked, await Vault.UnlockWithHelloAsync(true, TestContext.Current.CancellationToken));
        var s = await ShowSettings();
        await Ui.Until(() => s.HelloText.Text!.Contains("舊金鑰"));
        _a.F.Keys.FailDelete = false;
        Ui.Click(s.ForgetButton);
        await Ui.Until(() => _a.F.Keys.Key is null && !s.ForgetButton.IsVisible);
        Assert.True(Vault.HelloEnabled);
        Assert.DoesNotContain("舊金鑰", s.HelloText.Text);
    }

    [AvaloniaFact]
    public async Task 畫面開著時刪掉舊金鑰按鈕就消失()
    {
        _a.F.CreateLegacy(_a.F.Entry());
        Key.KeyStatus = UserKeyStatus.None;
        Assert.True(await Vault.UnlockLegacyAsync());
        var s = await ShowSettings();
        Assert.True(s.ForgetButton.IsVisible);
        await Vault.ChangePasswordAsync(Password, "second password 2");
        await Ui.Until(() => !s.ForgetButton.IsVisible);
    }

    [AvaloniaTheory, InlineData(true), InlineData(false)]
    public async Task 解鎖後立刻關閉視窗不出錯(bool renew)
    {
        if (renew) { await _a.F.LockedWithHello(); Key.Hardware = null; await Vault.UnlockWithHelloAsync(true, TestContext.Current.CancellationToken); }
        else _a.F.CreateLegacy();
        _a.Show();
        _a.Window.Hide();
        await Vault.UnlockAsync(Password);
        await Settle();
        Assert.Equal((VaultState.Unlocked, 0), (Vault.State, Key.Prompts));
        Assert.Empty(_a.Window.OwnedWindows);
    }

    [AvaloniaFact]
    public async Task 開啟Hello不會丟掉還沒儲存的環境()
    {
        var s = await OpenSettings();
        await Ui.Until(() => s.HelloButton.IsEffectivelyEnabled);
        var row = s.EnvironmentList.Items.Cast<EnvironmentRow>().First();
        row.Name = "改到一半";
        Ui.Click(s.HelloButton);
        await Ui.Until(() => s.StatusText.Text?.Contains("已開啟") == true && s.HelloButton.IsEffectivelyEnabled);
        Assert.Contains(s.EnvironmentList.Items.Cast<EnvironmentRow>(), r => r.Name == "改到一半");
    }

    [AvaloniaFact]
    public async Task 沒有Hello的舊設定可在設定頁關閉()
    {
        _a.F.CreateLegacy(_a.F.Entry());
        Key.KeyStatus = UserKeyStatus.None;
        Assert.True(await Vault.UnlockLegacyAsync());
        var s = await ShowSettings();
        Ui.Click(s.ForgetButton);
        await Ui.Until(() => _a.F.Keys.Key is null && !s.ForgetButton.IsVisible);
        Assert.False(Vault.Settings.RememberComputer);
    }
}
