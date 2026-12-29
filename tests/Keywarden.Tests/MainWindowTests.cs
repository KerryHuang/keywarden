using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keywarden.App;
using Keywarden.App.Views;

namespace Keywarden.Tests;

public sealed class MainWindowTests : IDisposable
{
    readonly AppFixture _a = new();
    public void Dispose() => _a.Dispose();

    static List<EntryRow> Rows(VaultView v) => [.. v.EntryList.Items.Cast<EntryRow>()];

    async Task<EntryEditor> OpenEditor(VaultView v)
    {
        Ui.Click(Ui.Button(v.EntryList, "編輯"));
        await Ui.Until(() => _a.Window.OwnedWindows.Count == 1);
        return Ui.Dialog<EntryEditor>(_a.Window);
    }

    [AvaloniaFact]
    public async Task 搜尋與環境篩選同時生效()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry("NP", "Dev", "np.example"), _a.F.Entry("DB", "Dev"), _a.F.Entry("DB", "PRD"));
        Assert.Equal(["DB/PRD", "DB/Dev", "NP/Dev"], Rows(v).Select(r => $"{r.Entry.Name}/{r.Entry.Environment}"));
        v.SearchInput.Text = "db";
        v.EnvironmentFilter.SelectedIndex = 3; // 全部、PRD、Staging、Dev
        Assert.Equal(("DB", "Dev"), (Assert.Single(Rows(v)).Entry.Name, Rows(v)[0].Entry.Environment));
    }

    [AvaloniaFact]
    public async Task 清單不洩漏密碼內容與長度()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry(password: "ab"), _a.F.Entry("NP", password: "a much longer secret"));
        Assert.Single(Rows(v).Select(r => r.PasswordText).Distinct());
        Assert.DoesNotContain(v.GetVisualDescendants().OfType<TextBlock>(), t => t.Text is "ab" or "a much longer secret");
    }

    [AvaloniaFact]
    public async Task 按住才顯示密碼放開就遮住()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry());
        var button = Ui.Button(v.EntryList, "顯示");
        var at = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), _a.Window)!.Value;
        _a.Window.MouseDown(at, MouseButton.Left);
        Assert.Equal("zzsecret", Rows(v)[0].PasswordText);
        _a.Window.MouseUp(new Point(5, 5), MouseButton.Left); // 移到別處放開也要遮住
        Dispatcher.UIThread.RunJobs();
        Assert.NotEqual("zzsecret", Rows(v)[0].PasswordText);
    }

    [AvaloniaFact]
    public async Task 複製密碼標記為機密並說明何時清空()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry());
        Ui.Click(v.EntryList.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CopyPassword"));
        Assert.Equal(("zzsecret", true), (_a.Clipboard.Text, _a.Clipboard.Secret));
        Assert.Contains("30 秒後", v.StatusText.Text);
        _a.F.Time.Advance(TimeSpan.FromSeconds(30));
        Assert.Null(_a.Clipboard.Text);
    }

    [AvaloniaFact]
    public async Task 主機與帳號可一鍵複製()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry());
        Ui.Click(v.EntryList.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CopyHost"));
        Assert.Equal(("db.example", false), (_a.Clipboard.Text, _a.Clipboard.Secret));
        Ui.Click(v.EntryList.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CopyAccount"));
        Assert.Equal("app", _a.Clipboard.Text);
    }

    [AvaloniaFact]
    public async Task 新增後存檔並顯示在清單()
    {
        var v = await _a.ShowUnlocked();
        Assert.True(v.EmptyPanel.IsVisible && v.EmptyImportButton.IsEffectivelyVisible);
        Ui.Click(v.EmptyAddButton);
        var e = Ui.Dialog<EntryEditor>(_a.Window);
        Assert.Contains("AI 看得到這一欄，不要寫密碼", e.DescriptionHint.Text);
        (e.NameInput.Text, e.HostInput.Text, e.AccountInput.Text, e.PasswordInput.Text) = ("OL", "ol.example", "me", " p ");
        e.EnvironmentInput.SelectedItem = "Staging";
        Ui.Click(e.SaveButton);
        Assert.Empty(_a.Window.OwnedWindows);
        Assert.False(v.EmptyPanel.IsVisible);
        var saved = Assert.Single(_a.Vault.Data!.Entries);
        Assert.Equal(("OL", "Staging", " p ", _a.F.Time.GetUtcNow()), (saved.Name, saved.Environment, saved.Password, saved.UpdatedAt));
        Assert.Equal("OL", Assert.Single(Rows(v)).Entry.Name);
    }

    [AvaloniaFact]
    public async Task 重複時在編輯器顯示錯誤且不關閉()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry());
        Ui.Click(v.AddButton);
        var e = Ui.Dialog<EntryEditor>(_a.Window);
        (e.NameInput.Text, e.HostInput.Text, e.AccountInput.Text) = ("資料庫", "DB.example", "app");
        e.EnvironmentInput.SelectedItem = "Staging";
        Ui.Click(e.SaveButton);
        Assert.Contains("已經有", e.ErrorText.Text);
        Assert.Single(_a.Window.OwnedWindows);
    }

    [AvaloniaFact]
    public async Task 存檔失敗時保留輸入內容()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry());
        var e = await OpenEditor(v);
        e.HostInput.Text = "new.example";
        using (new FileStream(_a.F.Store.FilePath + ".tmp", FileMode.Create, FileAccess.ReadWrite, FileShare.None)) Ui.Click(e.SaveButton);
        Assert.Contains("無法讀寫檔案", e.ErrorText.Text);
        Assert.Equal("new.example", e.HostInput.Text);
        Ui.Click(e.SaveButton);
        Assert.Equal("new.example", _a.Vault.Data!.Entries[0].Host);
    }

    [AvaloniaFact]
    public async Task 刪除前要確認()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry());
        Ui.Click(Ui.Button(v.EntryList, "刪除"));
        Ui.Click(Ui.Dialog<ConfirmDialog>(_a.Window).CancelButton);
        Assert.Single(_a.Vault.Data!.Entries);
        Ui.Click(Ui.Button(v.EntryList, "刪除"));
        Ui.Click(Ui.Dialog<ConfirmDialog>(_a.Window).OkButton);
        await Ui.Until(() => _a.Vault.Data!.Entries.IsEmpty);
        Assert.True(v.EmptyPanel.IsVisible);
    }

    [AvaloniaFact]
    public async Task 編輯中上鎖會關閉視窗且不寫入()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry());
        var e = await OpenEditor(v);
        e.HostInput.Text = "new.example";
        _a.F.Time.Advance(TimeSpan.FromMinutes(15));
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(_a.Window.OwnedWindows);
        Assert.True(string.IsNullOrEmpty(e.PasswordInput.Text));
        _a.View<UnlockView>();
        await _a.Vault.UnlockAsync(VaultFixture.Password);
        Assert.Equal("db.example", _a.Vault.Data!.Entries[0].Host);
    }

    [AvaloniaFact]
    public async Task 在編輯器打字會重新計時()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry());
        var e = await OpenEditor(v);
        _a.F.Time.Advance(TimeSpan.FromMinutes(14));
        e.HostInput.Focus();
        e.KeyPress(Key.A, RawInputModifiers.None, PhysicalKey.A, "a");
        _a.F.Time.Advance(TimeSpan.FromMinutes(14));
        Assert.Equal(VaultState.Unlocked, _a.Vault.State);
    }

    [AvaloniaFact]
    public async Task 關閉視窗只是隱藏()
    {
        await _a.ShowUnlocked(_a.F.Entry());
        _a.Window.Close();
        Assert.False(_a.Window.IsVisible);
        _a.Window.Show();
        Assert.True(_a.Window.IsVisible);
    }

    [AvaloniaFact]
    public async Task 按上鎖回到解鎖畫面()
    {
        Ui.Click((await _a.ShowUnlocked(_a.F.Entry())).LockButton);
        _a.View<UnlockView>();
    }

    [AvaloniaFact]
    public async Task 編輯器中複製已顯示的密碼也走剪貼簿保護()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry());
        var e = await OpenEditor(v);
        Assert.False(e.PasswordInput.CanCopy);
        e.PasswordInput.PasswordChar = '\0';
        e.PasswordInput.Focus();
        e.PasswordInput.SelectAll();
        e.PasswordInput.Copy();
        await Ui.Until(() => _a.Clipboard.Text is not null);
        Assert.Equal(("zzsecret", true), (_a.Clipboard.Text, _a.Clipboard.Secret));
        e.PasswordInput.Cut();
        Assert.Equal("zzsecret", e.PasswordInput.Text);
    }

    [AvaloniaFact]
    public async Task 編輯器按住才顯示密碼放開就遮住()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry());
        var e = await OpenEditor(v);
        var b = e.RevealButton;
        e.MouseDown(b.TranslatePoint(new Point(b.Bounds.Width / 2, b.Bounds.Height / 2), e)!.Value, MouseButton.Left);
        Assert.Equal('\0', e.PasswordInput.PasswordChar);
        e.MouseUp(new Point(5, 5), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal('●', e.PasswordInput.PasswordChar);
    }
}
