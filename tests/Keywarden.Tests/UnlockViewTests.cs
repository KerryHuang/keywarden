using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Headless.XUnit;
using Keywarden.App;
using Keywarden.App.Views;

namespace Keywarden.Tests;

public sealed class UnlockViewTests : IDisposable
{
    const string Password = VaultFixture.Password;
    readonly AppFixture _a = new();
    public void Dispose() => _a.Dispose();

    UnlockView Show() { _a.Show(); return _a.View<UnlockView>(); }

    [AvaloniaFact]
    public void 建立時兩次密碼不同不能送出()
    {
        var v = Show();
        (v.PasswordInput.Text, v.RepeatInput.Text) = (Password, "first password 2");
        Ui.Click(v.SubmitButton);
        Assert.Contains("兩次輸入的密碼不同", v.ErrorText.Text);
        Assert.False(_a.F.Store.Exists);
    }

    [AvaloniaFact]
    public async Task 建立時密碼太短會說明原因()
    {
        var v = Show();
        (v.PasswordInput.Text, v.RepeatInput.Text) = ("short", "short");
        Ui.Click(v.SubmitButton);
        await Ui.Until(() => v.ErrorText.IsVisible);
        Assert.Contains("至少 12 字元", v.ErrorText.Text);
    }

    [AvaloniaFact]
    public void 建立畫面說明忘記密碼無法救回() => Assert.Contains("忘記主密碼就無法救回", Show().Message.Text);

    [AvaloniaFact]
    public async Task 建立完成後提醒另存加密備份()
    {
        var v = Show();
        (v.PasswordInput.Text, v.RepeatInput.Text) = (Password, Password);
        Ui.Click(v.SubmitButton);
        await Ui.Until(() => _a.Window.Content is VaultView);
        var vault = _a.View<VaultView>();
        Assert.True(vault.BackupReminder.IsVisible);
        Ui.Click(vault.ReminderDismissButton);
        Assert.False(vault.BackupReminder.IsVisible);
    }

    [AvaloniaFact]
    public async Task 解鎖期間不能重複送出且完成後進入清單()
    {
        _a.F.CreateFile(_a.F.Entry());
        var v = Show();
        v.PasswordInput.Text = Password;
        // 不用 Ui.Click：它會處理排隊的工作，快的電腦可能在檢查前就解鎖完成
        v.SubmitButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(v.SubmitButton.IsEffectivelyEnabled);
        Assert.True(string.IsNullOrEmpty(v.PasswordInput.Text));
        await Ui.Until(() => _a.Window.Content is VaultView);
        Assert.False(_a.View<VaultView>().BackupReminder.IsVisible);
    }

    [AvaloniaFact]
    public async Task 密碼錯誤時可再試一次()
    {
        _a.F.CreateFile();
        var v = Show();
        v.PasswordInput.Text = "wrong password!";
        Ui.Click(v.SubmitButton);
        await Ui.Until(() => v.ErrorText.IsVisible);
        Assert.Equal("密碼錯誤，或檔案已損壞", v.ErrorText.Text);
        Assert.True(v.SubmitButton.IsEnabled);
        Assert.Equal(VaultState.Locked, _a.Vault.State);
    }

    [AvaloniaFact]
    public async Task 檔案損壞時可從備份還原且不提供建立新檔()
    {
        _a.F.CreateFile(_a.F.Entry());
        File.WriteAllText(_a.F.Store.FilePath, "damaged");
        var v = Show();
        v.PasswordInput.Text = Password;
        Ui.Click(v.SubmitButton);
        await Ui.Until(() => v.ErrorText.IsVisible);
        Assert.False(v.CreateNewButton.IsVisible);
        v.BackupPanel.IsExpanded = true;
        await Ui.Until(() => v.RestoreButton.IsEffectivelyVisible);
        Ui.Click(v.RestoreButton);
        v = _a.View<UnlockView>();
        v.PasswordInput.Text = Password;
        Ui.Click(v.SubmitButton);
        await Ui.Until(() => _a.Vault.State == VaultState.Unlocked);
    }

    [AvaloniaFact]
    public void 保管檔不見但有備份時先提供還原()
    {
        _a.F.CreateFile(_a.F.Entry());
        File.Delete(_a.F.Store.FilePath);
        var v = Show();
        Assert.Contains("找不到保管檔", v.Heading.Text);
        Assert.True(v.BackupPanel.IsExpanded);
        Assert.False(v.PasswordInput.IsEffectivelyVisible);
        Ui.Click(v.CreateNewButton);
        Assert.True(v.RepeatInput.IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public async Task 已記住時按一下就解鎖且不自動解鎖()
    {
        _a.F.CreateFile();
        await _a.Vault.UnlockAsync(Password);
        await _a.Vault.SetRememberAsync(true);
        _a.Vault.Lock();
        var v = Show();
        Assert.Equal(VaultState.Locked, _a.Vault.State);
        Assert.False(v.PasswordInput.IsEffectivelyVisible);
        Ui.Click(v.SubmitButton);
        await Ui.Until(() => _a.Vault.State == VaultState.Unlocked);
    }

    [AvaloniaFact]
    public async Task 記住的金鑰失效時改為輸入主密碼()
    {
        _a.F.CreateFile();
        await _a.Vault.UnlockAsync(Password);
        await _a.Vault.SetRememberAsync(true);
        _a.Vault.Lock();
        _a.F.Keys.Key = null;
        var v = Show();
        Ui.Click(v.SubmitButton);
        await Ui.Until(() => v.PasswordInput.IsEffectivelyVisible);
        Assert.Contains("請輸入主密碼", v.ErrorText.Text);
    }

    [AvaloniaFact]
    public void 電腦鎖定時清掉還沒送出的主密碼()
    {
        _a.F.CreateFile();
        var v = Show();
        v.PasswordInput.Text = Password;
        _a.Vault.Lock();
        Assert.True(string.IsNullOrEmpty(v.PasswordInput.Text));
    }

    [AvaloniaFact]
    public async Task 程式要求時說明原因並等到解鎖()
    {
        _a.F.CreateFile();
        _a.Vault.Lock();
        var window = new Keywarden.App.Views.MainWindow(_a.Services);
        var approver = new Keywarden.App.Broker.UiApprover(_a.Vault, window.ShowNotice, _a.F.Time);
        var asked = approver.RequestUnlockAsync("排程\n", TestContext.Current.CancellationToken);
        Assert.Contains("排程⟨U+000A⟩", ((UnlockView)window.Content!).NoticeText.Text);
        Assert.False(asked.IsCompleted);
        await _a.Vault.UnlockAsync(Password);
        Assert.True(await asked.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken));
        _a.Vault.Lock();
        asked = approver.RequestUnlockAsync("排程", TestContext.Current.CancellationToken);
        _a.F.Time.Advance(TimeSpan.FromMinutes(2));
        Assert.False(await asked.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken));
        window.CloseForExit();
    }

    [AvaloniaFact]
    public async Task 第一次啟動可從檔案還原()
    {
        using var other = new VaultFixture();
        other.CreateFile(other.Entry("另一台"));
        _a.Files.BackupPath = other.Store.FilePath;
        var v = Show();
        v.BackupPanel.IsExpanded = true;
        await Ui.Until(() => v.RestoreFileButton.IsEffectivelyVisible);
        Assert.False(v.RestoreButton.IsEffectivelyVisible);
        Ui.Click(v.RestoreFileButton);
        await Ui.Until(() => _a.Vault.State == VaultState.Locked);
        await _a.Vault.UnlockAsync(Password);
        Assert.Equal("另一台", Assert.Single(_a.Vault.Data!.Entries).Name);
    }

    [AvaloniaFact]
    public async Task 解鎖畫面可從檔案還原()
    {
        _a.F.CreateFile(_a.F.Entry());
        var copy = _a.F.Dir["copy.kwv"];
        File.WriteAllBytes(copy, _a.F.Store.ReadSealed());
        File.WriteAllText(_a.F.Store.FilePath, "damaged");
        var v = Show();
        v.BackupPanel.IsExpanded = true;
        await Ui.Until(() => v.RestoreFileButton.IsEffectivelyVisible);
        _a.Files.BackupPath = _a.F.Dir.Write("note.kwv", "hello");
        Ui.Click(v.RestoreFileButton);
        await Ui.Until(() => v.ErrorText.IsVisible && v.IsEnabled);
        Assert.Equal("damaged", File.ReadAllText(_a.F.Store.FilePath));
        _a.Files.BackupPath = copy;
        Ui.Click(v.RestoreFileButton);
        await Ui.Until(() => _a.Window.Content != v);
        await _a.Vault.UnlockAsync(Password);
        Assert.Single(_a.Vault.Data!.Entries);
    }
}
