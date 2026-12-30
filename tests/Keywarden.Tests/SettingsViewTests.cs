using Avalonia.Headless.XUnit;
using Keywarden.App;
using Keywarden.App.Views;

namespace Keywarden.Tests;

public sealed class SettingsViewTests : IDisposable
{
    const string Next = "second password 2";
    readonly AppFixture _a = new();
    public void Dispose() => _a.Dispose();

    async Task<SettingsView> Open()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry());
        v.Tabs.SelectedIndex = 3;
        await Ui.Until(() => v.Settings.RememberButton.IsEffectivelyVisible);
        return v.Settings;
    }

    [AvaloniaFact]
    public async Task 開啟記住電腦前先說明風險()
    {
        var s = await Open();
        Ui.Click(s.RememberButton);
        var confirm = Ui.Dialog<ConfirmDialog>(_a.Window);
        Assert.Contains("同一登入帳號下的惡意程式可能取得金鑰", confirm.MessageText.Text);
        Ui.Click(confirm.CancelButton);
        Assert.Null(_a.F.Keys.Key);
        Ui.Click(s.RememberButton);
        Ui.Click(Ui.Dialog<ConfirmDialog>(_a.Window).OkButton);
        await Ui.Until(() => _a.Vault.Settings.RememberComputer);
        Assert.NotNull(_a.F.Keys.Key);
        Ui.Click(s.RememberButton);
        await Ui.Until(() => _a.F.Keys.Key is null);
    }

    [AvaloniaFact]
    public async Task 金鑰中心失敗時顯示原因()
    {
        var s = await Open();
        _a.F.Keys.FailSave = true;
        Ui.Click(s.RememberButton);
        Ui.Click(Ui.Dialog<ConfirmDialog>(_a.Window).OkButton);
        await Ui.Until(() => s.StatusText.Text?.Contains("寫入失敗") == true);
        Assert.False(_a.Vault.Settings.RememberComputer);
    }

    [AvaloniaFact]
    public async Task 自動上鎖分鐘數會保存()
    {
        var s = await Open();
        Assert.Equal(15, s.AutoLockInput.Value);
        s.AutoLockInput.Value = 30;
        Assert.Equal(30, _a.F.Settings.Current.AutoLockMinutes);
    }

    [AvaloniaFact]
    public async Task 開機啟動以隱藏方式執行()
    {
        var s = await Open();
        s.StartupInput.IsChecked = true;
        Assert.Equal("\"keywarden.exe\" --hidden", _a.Startup.Content);
        s.StartupInput.IsChecked = false;
        Assert.Null(_a.Startup.Content);
    }

    [AvaloniaFact]
    public async Task 使用中的環境刪除時顯示原因()
    {
        var s = await Open();
        var row = s.EnvironmentList.Items.Cast<EnvironmentRow>().Single(r => r.Name == "Staging");
        s.DeleteEnvironment(row);
        Assert.Contains("1 筆", s.StatusText.Text);
        Assert.NotNull(_a.Vault.Data!.FindEnvironment("Staging"));
    }

    [AvaloniaFact]
    public async Task 環境可新增改名並反映在清單()
    {
        var s = await Open();
        Ui.Click(s.AddEnvironmentButton);
        var added = s.EnvironmentList.Items.Cast<EnvironmentRow>().Last();
        Assert.True(added.AlwaysAsk);
        added.Name = "UAT";
        s.SaveEnvironment(added);
        var staging = s.EnvironmentList.Items.Cast<EnvironmentRow>().Single(r => r.Name == "Staging");
        staging.Name = "STG";
        s.SaveEnvironment(staging);
        Assert.Equal(["PRD", "STG", "Dev", "UAT"], _a.Vault.Data!.Environments.Select(e => e.Name));
        var view = _a.View<VaultView>();
        Assert.Equal("STG", Assert.IsType<EntryRow>(view.EntryList.Items[0]).Entry.Environment);
        Assert.Equal(["正式", "STG", "開發", "UAT"], Ui.Items(view.EnvironmentNav).Select(i => i.Text));
    }

    [AvaloniaFact]
    public async Task 變更主密碼()
    {
        var s = await Open();
        (s.CurrentPasswordInput.Text, s.NewPasswordInput.Text, s.NewRepeatInput.Text) = (VaultFixture.Password, Next, "different 12345");
        Ui.Click(s.ChangePasswordButton);
        Assert.Contains("兩次輸入的密碼不同", s.StatusText.Text);
        s.NewRepeatInput.Text = Next;
        Ui.Click(s.ChangePasswordButton);
        await Ui.Until(() => s.StatusText.Text == "主密碼已變更");
        Assert.True(string.IsNullOrEmpty(s.NewPasswordInput.Text));
        Assert.True(await _a.Vault.VerifyPasswordAsync(Next));
    }

    [AvaloniaFact]
    public async Task 從備份還原要確認並重新解鎖()
    {
        var s = await Open();
        Ui.Click(s.RestoreButton);
        Ui.Click(Ui.Dialog<ConfirmDialog>(_a.Window).OkButton);
        await Ui.Until(() => _a.Vault.State == VaultState.Locked);
        _a.View<UnlockView>();
    }

    [AvaloniaFact]
    public async Task 備份失敗時主視窗提醒並可查看()
    {
        var folder = _a.F.Dir["offline"];
        _a.F.Settings.Save(_a.F.Settings.Current with { BackupFolders = [folder], AutoLockMinutes = 240 });
        _a.RestartBackups();
        var v = await _a.ShowUnlocked(_a.F.Entry());
        await Ui.Until(() => v.BackupFailure.IsVisible);
        Assert.Contains(folder, v.BackupFailureText.Text);
        Ui.Click(v.BackupFailureButton);
        await Ui.Until(() => v.Settings.AddFolderButton.IsEffectivelyVisible);
        Assert.Contains("找不到資料夾", Assert.IsType<BackupRow>(Assert.Single(v.Settings.FolderList.Items)).Text);
        Directory.CreateDirectory(folder);
        _a.F.Time.Advance(TimeSpan.FromHours(1));
        await Ui.Until(() => !v.BackupFailure.IsVisible);
        Assert.Contains("上次備份", Assert.IsType<BackupRow>(Assert.Single(v.Settings.FolderList.Items)).Text);
    }

    [AvaloniaFact]
    public async Task 可加入與移除備份位置()
    {
        var s = await Open();
        Assert.Contains(_a.F.Store.BackupDirectory, s.DefaultFolderText.Text);
        Ui.Click(s.AddFolderButton); // 取消選擇
        Assert.Empty(s.FolderList.Items);
        _a.Files.FolderPath = Directory.CreateDirectory(_a.F.Dir["cloud"]).FullName;
        Ui.Click(s.AddFolderButton);
        await Ui.Until(() => s.FolderList.Items.OfType<BackupRow>().Any(r => r.Text.Contains("上次備份")));
        Ui.Click(s.AddFolderButton);
        await Ui.Until(() => s.StatusText.Text?.Contains("已經在清單裡") == true);
        Ui.Click(Ui.Button(s.FolderList, "移除"));
        Assert.Empty(s.FolderList.Items);
        Assert.Single(Directory.GetFiles(_a.F.Dir["cloud"], "*.kwv", SearchOption.AllDirectories));
    }

    [AvaloniaFact]
    public async Task 設定頁可從檔案還原()
    {
        var s = await Open();
        var copy = _a.F.Dir["copy.kwv"];
        File.WriteAllBytes(copy, _a.F.Store.ReadSealed());
        _a.Vault.Save(_a.Vault.Data!.Upsert(_a.F.Entry("之後加的")));
        _a.Files.BackupPath = copy;
        Ui.Click(s.RestoreFileButton);
        await Ui.Until(() => _a.Window.OwnedWindows.Count == 1);
        Ui.Click(Ui.Dialog<ConfirmDialog>(_a.Window).OkButton);
        await Ui.Until(() => _a.Vault.State == VaultState.Locked);
        await _a.Vault.UnlockAsync(VaultFixture.Password);
        Assert.Equal("資料庫", Assert.Single(_a.Vault.Data!.Entries).Name);
    }
}
