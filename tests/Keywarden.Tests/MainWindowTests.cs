using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keywarden.App;
using Keywarden.App.Views;
using Keywarden.Core.Vault;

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
        Ui.Click(Ui.Nav(v.EnvironmentNav, "開發"));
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
        var button = Ui.Button(v.EntryList, "按住顯示密碼");
        var at = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), _a.Window)!.Value;
        v.SearchInput.Focus();
        _a.Window.MouseDown(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("zzsecret", Rows(v)[0].PasswordText);
        _a.Window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.NotEqual("zzsecret", Rows(v)[0].PasswordText);
        _a.Window.MouseDown(at, MouseButton.Left);
        _a.Window.MouseMove(new Point(5, 5), RawInputModifiers.LeftMouseButton); // 還按著，但已經移開
        Dispatcher.UIThread.RunJobs();
        Assert.NotEqual("zzsecret", Rows(v)[0].PasswordText);
        _a.Window.MouseUp(new Point(5, 5), MouseButton.Left);
    }

    [AvaloniaTheory, InlineData(PhysicalKey.Space), InlineData(PhysicalKey.Enter)]
    public async Task 鍵盤按住也能顯示密碼(PhysicalKey key)
    {
        var v = await _a.ShowUnlocked(_a.F.Entry());
        Ui.Button(v.EntryList, "按住顯示密碼").Focus(NavigationMethod.Tab);
        _a.Window.KeyPressQwerty(key, RawInputModifiers.None);
        Assert.Equal("zzsecret", Rows(v)[0].PasswordText);
        _a.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
        Assert.NotEqual("zzsecret", Rows(v)[0].PasswordText);
        _a.Window.KeyPressQwerty(key, RawInputModifiers.None);
        v.SearchInput.Focus();
        Dispatcher.UIThread.RunJobs();
        Assert.NotEqual("zzsecret", Rows(v)[0].PasswordText);
    }

    [AvaloniaFact]
    public async Task 上鎖後舊畫面不留帳密()
    {
        var v = await _a.ShowUnlocked(In("SQL"));
        v.SearchInput.Text = "db";
        Dispatcher.UIThread.RunJobs();
        (v.Settings.CurrentPasswordInput.Text, v.Settings.NewPasswordInput.Text, v.Settings.NewRepeatInput.Text) = ("a", "b", "c");
        _a.Vault.Lock();
        _a.View<UnlockView>();
        Assert.Equal("", v.Settings.CurrentPasswordInput.Text + v.Settings.NewPasswordInput.Text + v.Settings.NewRepeatInput.Text);
        Assert.Equal((0, 0, 0, ""), (v.EntryList.ItemCount, v.CategoryNav.ItemCount, v.EnvironmentNav.ItemCount, v.SearchInput.Text));
    }

    [AvaloniaFact]
    public async Task 類別消失時連環境篩選一起解除()
    {
        var v = await _a.ShowUnlocked(In("SQL", "A", "Dev"), In("網站", "B", "PRD"));
        Ui.Click(Ui.Nav(v.CategoryNav, "SQL"));
        Ui.Click(Ui.Nav(v.EnvironmentNav, "開發"));
        var e = await OpenEditor(v);
        e.CategoryInput.Text = "網站";
        Ui.Click(e.SaveButton);
        await Ui.Until(() => Rows(v).Count == 2);
        Assert.Contains("selected", v.AllButton.Classes);
    }

    [AvaloniaFact]
    public async Task 只改類別大小寫時仍停在該類別()
    {
        var v = await _a.ShowUnlocked(In("sql", "A"), In("網站", "B"));
        Ui.Click(Ui.Nav(v.CategoryNav, "sql"));
        var e = await OpenEditor(v);
        e.CategoryInput.Text = "SQL";
        Ui.Click(e.SaveButton);
        await Ui.Until(() => Ui.Items(v.CategoryNav).Any(i => i.Text == "SQL"));
        Assert.Contains("selected", Ui.Nav(v.CategoryNav, "SQL").Classes);
        Assert.Single(Rows(v));
    }

    [AvaloniaFact]
    public async Task 類別可用鍵盤輸入並按Enter儲存()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry());
        var e = await OpenEditor(v);
        e.CategoryInput.GetVisualDescendants().OfType<TextBox>().Single().Focus();
        e.KeyTextInput("網路設備");
        e.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await Ui.Until(() => !e.IsVisible);
        Assert.Equal("網路設備", _a.Vault.Data!.Entries[0].Category);
        Assert.Equal((0, ""), (e.CategoryInput.ItemCount, e.CategoryInput.Text ?? ""));
        e = await OpenEditor(v);
        e.CategoryInput.GetVisualDescendants().OfType<TextBox>().Single().Focus();
        e.KeyPressQwerty(PhysicalKey.A, RawInputModifiers.Control);
        e.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
        e.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await Ui.Until(() => !e.IsVisible);
        Assert.Equal("", _a.Vault.Data!.Entries[0].Category);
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

    static Button Copy(VaultView v, string name, int row = 0) => v.EntryList.GetVisualDescendants().OfType<Button>().Where(b => b.Name == name).ElementAt(row);
    static bool Done(Button b) => b.Classes.Contains("done") && ToolTip.GetIsOpen(b);

    [AvaloniaFact]
    public async Task 複製後按鈕顯示已複製並在幾秒後恢復()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry());
        var b = Copy(v, "CopyPassword");
        var (icon, tip) = (((Avalonia.Controls.Shapes.Path)b.Content!).Data, ToolTip.GetTip(b));
        Ui.Click(b);
        Assert.True(Done(b));
        Assert.Contains("已複製密碼", (string)ToolTip.GetTip(b)!);
        Assert.NotSame(icon, ((Avalonia.Controls.Shapes.Path)b.Content!).Data);
        await Ui.Until(() => !b.Classes.Contains("done"));
        Assert.Equal((icon, tip, false), (((Avalonia.Controls.Shapes.Path)b.Content!).Data, ToolTip.GetTip(b), ToolTip.GetIsOpen(b)));
    }

    [AvaloniaFact]
    public async Task 只有最後按的一顆顯示已複製()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry("A"), _a.F.Entry("B"));
        var (first, second) = (Copy(v, "CopyHost"), Copy(v, "CopyHost", 1));
        Ui.Click(first);
        Ui.Click(second);
        Assert.Equal((false, true), (first.Classes.Contains("done"), Done(second)));
        Assert.Equal("複製主機", ToolTip.GetTip(first));
        Ui.Click(second); // 連按不會把「已複製」當成原本的提示
        await Ui.Until(() => !second.Classes.Contains("done"));
        Assert.Equal("複製主機", ToolTip.GetTip(second));
    }

    [AvaloniaFact]
    public async Task 複製失敗時不顯示已複製()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry());
        var b = Copy(v, "CopyAccount");
        Ui.Click(b);
        Assert.True(Done(b));
        _a.Clipboard.Busy = true;
        Ui.Click(b);
        for (var i = 0; i < 3; i++) _a.F.Time.Advance(TimeSpan.FromMilliseconds(100));
        await Ui.Until(() => { _a.F.Time.Advance(TimeSpan.FromMilliseconds(100)); return v.StatusText.Text?.Contains("剪貼簿正被") == true; });
        Assert.DoesNotContain("done", b.Classes);
    }

    [AvaloniaFact]
    public async Task 等剪貼簿時列已換成別筆就不顯示在按鈕上()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry());
        var b = Copy(v, "CopyHost");
        _a.Clipboard.Busy = true;
        Ui.Click(b);
        b.DataContext = new EntryRow(_a.F.Entry("B"), "", "");
        _a.Clipboard.Busy = false;
        await Ui.Until(() => { _a.F.Time.Advance(TimeSpan.FromMilliseconds(100)); return v.StatusText.Text?.Contains("已複製主機") == true; });
        Assert.DoesNotContain("done", b.Classes);
    }

    [AvaloniaFact]
    public async Task 列換成別筆時不留下已複製()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry());
        var b = Copy(v, "CopyHost");
        Ui.Click(b);
        b.DataContext = new EntryRow(_a.F.Entry("B"), "", "");
        Assert.DoesNotContain("done", b.Classes);
    }

    [AvaloniaFact]
    public async Task 重新產生密碼時按鈕有回應()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry());
        Ui.Click(v.AddButton);
        var e = Ui.Dialog<EntryEditor>(_a.Window);
        Dispatcher.UIThread.RunJobs();
        Ui.Click(e.GenerateButton);
        Assert.Contains("已產生", ToolTip.GetTip(e.GenerateButton) as string);
        Assert.True(ToolTip.GetIsOpen(e.GenerateButton));
    }

    [AvaloniaFact]
    public async Task 設定頁捲到下方時仍看得到結果()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry());
        v.Tabs.SelectedIndex = 3;
        await Ui.Until(() => v.Settings.CheckUpdateButton.IsEffectivelyVisible);
        v.Settings.CheckUpdateButton.BringIntoView();
        (v.Settings.CurrentPasswordInput.Text, v.Settings.NewPasswordInput.Text, v.Settings.NewRepeatInput.Text) = ("a", "b", "c");
        v.Settings.ChangePasswordButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("兩次輸入的密碼不同", v.Settings.StatusText.Text);
        var top = v.Settings.StatusText.TranslatePoint(default, _a.Window)!.Value.Y;
        Assert.InRange(top, 0, _a.Window.ClientSize.Height - v.Settings.StatusText.Bounds.Height);
        Assert.True(v.Settings.StatusText.IsEffectivelyVisible);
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
        Assert.Contains("AI 看得到類別與說明，不要寫密碼", e.DescriptionHint.Text);
        (e.NameInput.Text, e.HostInput.Text, e.AccountInput.Text, e.PasswordInput.Text) = ("OL", "ol.example", "me", " p ");
        e.EnvironmentInput.SelectedItem = "測試";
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
        e.EnvironmentInput.SelectedItem = "測試";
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
    public async Task 刪除後可以立刻復原()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry());
        var entry = _a.Vault.Data!.Entries[0];
        Ui.Click(Ui.Button(v.EntryList, "刪除"));
        Assert.Empty(_a.Window.OwnedWindows);
        Assert.Empty(_a.Vault.Data!.Entries);
        Assert.Equal(("已移到最近刪除", true, true, "1"), (v.StatusText.Text, v.UndoButton.IsVisible, v.EmptyPanel.IsVisible, v.DeletedCount.Text));
        Ui.Click(v.UndoButton);
        Assert.Equal(entry, Assert.Single(_a.Vault.Data!.Entries));
        Assert.Equal((false, "0"), (v.UndoButton.IsVisible, v.DeletedCount.Text));
    }

    [AvaloniaFact]
    public async Task 最近刪除頁可復原或確認後永久刪除()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry("A"), _a.F.Entry("B"));
        Ui.Click(Ui.Button(v.EntryList, "刪除"));
        _a.F.Time.Advance(TimeSpan.FromMinutes(1));
        Ui.Click(Ui.Button(v.EntryList, "刪除"));
        Ui.Click(v.DeletedButton);
        var rows = v.Deleted.List.Items.Cast<DeletedRow>().ToList();
        Assert.Equal([("B", "30 天"), ("A", "30 天")], rows.Select(r => (r.Row.Entry.Name, r.Remaining)));
        Assert.DoesNotContain(v.Deleted.GetVisualDescendants().OfType<TextBlock>(), t => t.Text is "zzsecret");
        Ui.Click(Ui.ByText(v.Deleted, "永久刪除"));
        Ui.Click(Ui.Dialog<ConfirmDialog>(_a.Window).CancelButton);
        Assert.Equal(2, _a.Vault.Data!.Deleted.Length);
        Ui.Click(Ui.ByText(v.Deleted, "永久刪除"));
        Ui.Click(Ui.Dialog<ConfirmDialog>(_a.Window).OkButton);
        await Ui.Until(() => _a.Vault.Data!.Deleted.Length == 1);
        Assert.False(v.UndoButton.IsVisible);
        Ui.Click(Ui.ByText(v.Deleted, "復原"));
        Assert.Equal(("A", 0, "已復原"), (Assert.Single(_a.Vault.Data!.Entries).Name, v.Deleted.List.ItemCount, v.Deleted.StatusText.Text));
        Assert.Single(Rows(v));
    }

    [AvaloniaFact]
    public async Task 已有相同帳密時復原說明原因並保留()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry());
        Ui.Click(Ui.Button(v.EntryList, "刪除"));
        _a.Vault.Save(_a.Vault.Data!.Upsert(_a.F.Entry()));
        Ui.Click(v.DeletedButton);
        Ui.Click(Ui.ByText(v.Deleted, "復原"));
        Assert.Contains("已經有", v.Deleted.StatusText.Text);
        Assert.Single(_a.Vault.Data!.Deleted);
        _a.Vault.Lock();
        Assert.Equal(0, v.Deleted.List.ItemCount);
    }

    async Task<EntryEditor> OpenNew(VaultView v) { Ui.Click(v.AddButton); await Task.Yield(); return Ui.Dialog<EntryEditor>(_a.Window); }
    static void Set(AutoCompleteBox box, string text) { box.Text = text; Dispatcher.UIThread.RunJobs(); }

    [AvaloniaFact]
    public async Task 名稱相同時帶出主機且不蓋掉自己填的()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry("DB", "PRD", "db-prd"), _a.F.Entry("DB", "Dev", "db-dev"), _a.F.Entry("NP", "Dev", "np.example"));
        var e = await OpenNew(v);
        Set(e.NameInput, "np");
        Assert.Equal("np.example", e.HostInput.Text);
        Set(e.NameInput, "db"); // 有兩個，還沒選環境
        Assert.Equal("", e.HostInput.Text ?? "");
        Assert.Equal(["db-dev", "db-prd"], e.HostInput.Items.Cast<string>());
        e.EnvironmentInput.SelectedIndex = 0;
        Assert.Equal("db-prd", e.HostInput.Text);
        e.EnvironmentInput.SelectedIndex = 2;
        Assert.Equal("db-dev", e.HostInput.Text);
        Set(e.NameInput, "db2");
        Assert.Equal("", e.HostInput.Text ?? "");
        e.HostInput.Text = "mine";
        Set(e.NameInput, "np");
        Assert.Equal("mine", e.HostInput.Text);
    }

    [AvaloniaFact]
    public async Task 從選單選的主機換環境也不變且存得進去()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry("DB", "PRD", "db-prd"), _a.F.Entry("DB", "Dev", "db-dev"));
        var e = await OpenNew(v);
        Set(e.NameInput, "DB");
        e.HostInput.SelectedItem = "db-prd";
        e.EnvironmentInput.SelectedIndex = 1;
        Assert.Equal("db-prd", e.HostInput.Text);
        Ui.Click(e.SaveButton);
        Assert.Equal(("Staging", "db-prd"), _a.Vault.Data!.Entries.Where(x => x.Environment == "Staging").Select(x => (x.Environment, x.Host)).Single());
    }

    [AvaloniaFact]
    public async Task 編輯時改名稱不動主機也沒有產生按鈕()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry("A", host: ""), _a.F.Entry("NP", host: "np.example"));
        var e = await OpenEditor(v);
        Assert.False(e.GenerateButton.IsVisible);
        Set(e.NameInput, "NP");
        Assert.Equal("", e.HostInput.Text ?? "");
    }

    [AvaloniaFact]
    public async Task 產生的密碼先遮住再按一次換一組()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry());
        var e = await OpenNew(v);
        Ui.Click(e.GenerateButton);
        var first = e.PasswordInput.Text!;
        Assert.Equal((PasswordGenerator.Length, '●'), (first.Length, e.PasswordInput.PasswordChar));
        Ui.Click(e.GenerateButton);
        Assert.NotEqual(first, e.PasswordInput.Text);
        Assert.Null(_a.Clipboard.Text);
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

    CredentialEntry In(string category, string name = "資料庫", string env = "Staging") => _a.F.Entry(name, env) with { Category = category };
    static IEnumerable<string> Names(VaultView v) => Rows(v).Select(r => $"{r.Entry.Name}/{r.Entry.Environment}");

    [AvaloniaFact]
    public async Task 類別與環境同時篩選再點一次取消()
    {
        var v = await _a.ShowUnlocked(In("SQL", "A"), In("SQL", "B", "Dev"), In("網站", "C", "Dev"), In("", "D"));
        var nav = Ui.Items(v.CategoryNav).Select(i => (i.Text, i.Count)).ToList();
        Assert.Equal(("未分類", 1), nav[^1]);
        Assert.Equivalent(new[] { ("SQL", 2), ("網站", 1) }, nav[..^1], strict: true); // 順序依電腦的語言而定
        Ui.Click(Ui.Nav(v.CategoryNav, "SQL"));
        Ui.Click(Ui.Nav(v.EnvironmentNav, "開發"));
        Assert.Equal(["B/Dev"], Names(v));
        Assert.Contains("selected", Ui.Nav(v.CategoryNav, "SQL").Classes);
        Ui.Click(Ui.Nav(v.CategoryNav, "SQL"));
        Assert.Equal(["B/Dev", "C/Dev"], Names(v));
        Ui.Click(v.AllButton);
        Assert.Equal(4, Rows(v).Count);
        Ui.Click(Ui.Nav(v.CategoryNav, "未分類"));
        Assert.Equal(["D/Staging"], Names(v));
    }

    [AvaloniaFact]
    public async Task 從其他頁點類別會回到清單且不取消篩選()
    {
        var v = await _a.ShowUnlocked(In("SQL", "A"), In("網站", "B"));
        Ui.Click(Ui.Nav(v.CategoryNav, "SQL"));
        Ui.Click(v.SettingsButton);
        Assert.Equal(3, v.Tabs.SelectedIndex);
        Assert.DoesNotContain("selected", Ui.Nav(v.CategoryNav, "SQL").Classes);
        Ui.Click(Ui.Nav(v.CategoryNav, "SQL"));
        Assert.Equal((0, "A/Staging"), (v.Tabs.SelectedIndex, Assert.Single(Names(v))));
    }

    [AvaloniaFact]
    public async Task 都沒填類別時只列未分類且筆數不隨搜尋改變()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry(), _a.F.Entry("NP"));
        Assert.Equal(("未分類", 2), Ui.Items(v.CategoryNav).Select(i => (i.Text, i.Count)).Single());
        v.SearchInput.Text = "np";
        await Ui.Until(() => Rows(v).Count == 1);
        Assert.Equal(("全部帳密 2", "全部帳密 2"), (Avalonia.Automation.AutomationProperties.GetName(v.AllButton), $"全部帳密 {v.AllCount.Text}"));
        Assert.Equal((2, "2"), (Ui.Items(v.EnvironmentNav).Single(i => i.Value == "Staging").Count, v.AllCount.Text));
    }

    [AvaloniaFact]
    public async Task 自訂類別存檔後出現在左側與選單()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry());
        var e = await OpenEditor(v);
        Assert.Equal(["資料庫", "作業系統", "網站"], e.CategoryInput.Items.Cast<string>());
        e.CategoryInput.Text = " 網路設備 ";
        Ui.Click(e.SaveButton);
        await Ui.Until(() => Ui.Items(v.CategoryNav).Any(i => i.Text == "網路設備"));
        Ui.Click(Ui.Nav(v.CategoryNav, "網路設備"));
        Ui.Click(v.AddButton);
        var add = Ui.Dialog<EntryEditor>(_a.Window);
        Assert.Contains("網路設備", add.CategoryInput.Items.Cast<string>());
        Assert.Equal("網路設備", add.CategoryInput.Text);
    }

    [AvaloniaFact]
    public async Task 從選單選類別也會存檔()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry());
        var e = await OpenEditor(v);
        e.CategoryInput.SelectedItem = "作業系統";
        Ui.Click(e.SaveButton);
        Assert.Equal("作業系統", _a.Vault.Data!.Entries[0].Category);
    }

    [AvaloniaFact]
    public async Task 篩選中的類別消失後回到全部()
    {
        var v = await _a.ShowUnlocked(In("SQL", "A"), In("網站", "B"));
        Ui.Click(Ui.Nav(v.CategoryNav, "SQL"));
        var e = await OpenEditor(v);
        e.CategoryInput.Text = "網站";
        Ui.Click(e.SaveButton);
        await Ui.Until(() => Rows(v).Count == 2);
        Assert.Contains("selected", v.AllButton.Classes);
    }

    [AvaloniaFact]
    public async Task 圖示按鈕都有名稱與提示()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry());
        var icons = v.EntryList.GetVisualDescendants().OfType<Button>().ToList();
        Assert.Equal(["複製主機", "複製帳號", "複製密碼", "按住顯示密碼", "編輯", "刪除"], icons.Select(ToolTip.GetTip));
        // 名稱要說得出是哪一筆
        Assert.All(icons, b => Assert.Equal($"{ToolTip.GetTip(b)} 資料庫 / 測試 / 主機 db.example / 帳號 app", Avalonia.Automation.AutomationProperties.GetName(b)));
    }

    [AvaloniaFact]
    public async Task 視窗太窄時隱藏說明欄()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry(description: "唯讀"));
        Assert.True(v.DescriptionTitle.IsVisible);
        _a.Window.Width = 860;
        await Ui.Until(() => !v.DescriptionTitle.IsVisible);
        Assert.Contains("唯讀", Rows(v)[0].NameTip);
    }

    [AvaloniaFact]
    public async Task 類別很多時仍按得到上鎖()
    {
        var v = await _a.ShowUnlocked([.. Enumerable.Range(0, 30).Select(i => In($"類別 {i} 很長很長很長很長的名稱", $"n{i}"))]);
        _a.Window.Height = 440;
        Dispatcher.UIThread.RunJobs();
        var bottom = v.LockButton.TranslatePoint(new Point(0, v.LockButton.Bounds.Height), _a.Window)!.Value.Y;
        Assert.InRange(bottom, 1, _a.Window.ClientSize.Height);
        Assert.InRange(Ui.Nav(v.CategoryNav, "類別 0 很長很長很長很長的名稱").Bounds.Width, 1, 200);
        var center = v.LockButton.TranslatePoint(new Point(20, v.LockButton.Bounds.Height / 2), _a.Window)!.Value;
        _a.Window.MouseDown(center, MouseButton.Left);
        _a.Window.MouseUp(center, MouseButton.Left);
        _a.View<UnlockView>();
    }

    [AvaloniaTheory, InlineData("Light"), InlineData("Dark")]
    public void 文字對比至少四點五(string theme)
    {
        Color Of(string key) => Application.Current!.TryGetResource(key, theme == "Dark" ? ThemeVariant.Dark : ThemeVariant.Light, out var b) ? ((ISolidColorBrush)b!).Color : throw new KeyNotFoundException(key);
        static double L(Color c) { double F(byte v) => v / 255.0 is var x && x <= .04045 ? x / 12.92 : Math.Pow((x + .055) / 1.055, 2.4); return .2126 * F(c.R) + .7152 * F(c.G) + .0722 * F(c.B); }
        void Check(string text, string back)
        {
            var (a, b) = (L(Of(text)), L(Of(back)));
            Assert.True((Math.Max(a, b) + .05) / (Math.Min(a, b) + .05) >= 4.5, $"{theme}：{text} 對 {back}");
        }
        foreach (var back in new[] { "WindowBrush", "SideBrush", "SelectedBrush", "HoverBrush", "NoticeBrush" }) Check("TextBrush", back);
        foreach (var back in new[] { "WindowBrush", "SideBrush", "SelectedBrush", "HoverBrush" }) Check("HintBrush", back);
        Check("ErrorBrush", "WindowBrush");
        Check("PrimaryTextBrush", "PrimaryBrush");
        Check("PrimaryTextBrush", "PrimaryHoverBrush");
        Check("SelectionTextBrush", "SelectionBackBrush");
    }

    [AvaloniaFact]
    public async Task 打開類別選單點選後按Esc不會存檔()
    {
        var v = await _a.ShowUnlocked(In("網路設備"));
        var e = await OpenEditor(v);
        e.CategoryInput.GetVisualDescendants().OfType<TextBox>().Single().Focus();
        e.KeyPressQwerty(PhysicalKey.F4, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.True(e.CategoryInput.IsDropDownOpen);
        Assert.All(Enumerable.Range(0, 4), i => Assert.True(e.CategoryInput.ContainerFromIndex(i)?.IsEffectivelyVisible));
        var item = e.CategoryInput.ContainerFromIndex(1)!;
        var root = TopLevel.GetTopLevel(item)!;
        var at = item.TranslatePoint(new Point(10, item.Bounds.Height / 2), root)!.Value;
        root.MouseDown(at, MouseButton.Left);
        root.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((false, "作業系統", true), (e.CategoryInput.IsDropDownOpen, e.CategoryInput.Text, e.IsVisible));
        e.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        await Ui.Until(() => !e.IsVisible);
        Assert.Equal("網路設備", _a.Vault.Data!.Entries[0].Category);
        Assert.Equal((null, 0, ""), (e.CategoryInput.SelectedItem, e.CategoryInput.ItemCount, e.CategoryInput.Text ?? ""));
    }

    [Fact]
    public void 主機與帳號交錯留空時按鈕名稱仍不同()
    {
        string Name(string host, string account) => new EntryRow(_a.F.Entry(host: host, account: account), "測試", "#107C10").DeleteLabel;
        Assert.NotEqual(Name("postgres", ""), Name("", "postgres"));
    }

    static TextBox HostBox(EntryEditor e) => e.HostInput.GetVisualDescendants().OfType<TextBox>().Single();

    [AvaloniaFact]
    public async Task 用鍵盤打回相同主機後換環境也不變()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry("DB", "PRD", "db-prd"), _a.F.Entry("DB", "Dev", "db-dev"));
        var e = await OpenNew(v);
        Set(e.NameInput, "DB");
        e.EnvironmentInput.SelectedIndex = 0;
        Assert.Equal("db-prd", e.HostInput.Text);
        HostBox(e).Focus();
        e.KeyPressQwerty(PhysicalKey.A, RawInputModifiers.Control);
        e.KeyTextInput("db-prd2");
        e.KeyPressQwerty(PhysicalKey.Backspace, RawInputModifiers.None);
        Assert.Equal("db-prd", e.HostInput.Text);
        e.EnvironmentInput.SelectedIndex = 2;
        Assert.Equal("db-prd", e.HostInput.Text);
        e.KeyPressQwerty(PhysicalKey.A, RawInputModifiers.Control);
        e.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None); // 清空後恢復自動帶入
        e.EnvironmentInput.SelectedIndex = 0;
        Assert.Equal("db-prd", e.HostInput.Text);
        e.EnvironmentInput.SelectedIndex = 2;
        Assert.Equal("db-dev", e.HostInput.Text);
    }

    [AvaloniaFact]
    public async Task 換篩選或換頁後不能再按復原()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry("A"), _a.F.Entry("B"), _a.F.Entry("C"), _a.F.Entry("D"));
        foreach (Action next in new Action[] { () => v.SearchInput.Text = "x", () => Ui.Click(v.SettingsButton), () => Ui.Click(v.AllButton) })
        {
            Ui.Click(v.AllButton);
            Ui.Click(Ui.Button(v.EntryList, "刪除"));
            Assert.True(v.UndoButton.IsVisible);
            next();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal((false, ""), (v.UndoButton.IsVisible, v.StatusText.Text));
            v.SearchInput.Text = "";
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task 復原失敗不清掉設定頁還沒儲存的環境()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry());
        Ui.Click(Ui.Button(v.EntryList, "刪除"));
        _a.Vault.Save(_a.Vault.Data!.Upsert(_a.F.Entry()));
        var before = v.Settings.EnvironmentList.Items.Cast<object>().First();
        Ui.Click(v.DeletedButton);
        Ui.Click(Ui.ByText(v.Deleted, "復原"));
        Assert.Same(before, v.Settings.EnvironmentList.Items.Cast<object>().First());
    }

    [AvaloniaFact]
    public async Task 永久刪除的確認寫出主機且資料列不外洩內容()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry());
        Ui.Click(Ui.Button(v.EntryList, "刪除"));
        Ui.Click(v.DeletedButton);
        var row = v.Deleted.List.Items.Cast<DeletedRow>().Single();
        Assert.DoesNotContain("db.example", row.ToString());
        Ui.Click(Ui.ByText(v.Deleted, "永久刪除"));
        Assert.Contains("db.example", Ui.Dialog<ConfirmDialog>(_a.Window).MessageText.Text);
    }

    [AvaloniaFact]
    public async Task 頁面開著時到期的項目會消失()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry("A"), _a.F.Entry("B"));
        Ui.Click(Ui.Button(v.EntryList, "刪除"));
        Ui.Click(Ui.Button(v.EntryList, "刪除"));
        Ui.Click(v.DeletedButton);
        var (first, second) = (_a.Vault.Data!.Deleted[0], _a.Vault.Data.Deleted[1]);
        _a.Vault.Save(_a.Vault.Data with { Deleted = [first with { DeletedAt = first.DeletedAt - DeletedEntry.Keep + TimeSpan.FromMinutes(5) }, second] });
        Assert.Equal(("2", 2), (v.DeletedCount.Text, v.Deleted.List.ItemCount));
        _a.F.Time.Advance(TimeSpan.FromMinutes(5));
        v.HideExpired();
        Assert.Equal(("1", 1), (v.DeletedCount.Text, v.Deleted.List.ItemCount));
        _a.Vault.Save(_a.Vault.Data with { Deleted = [second with { DeletedAt = _a.F.Time.GetUtcNow() - DeletedEntry.Keep + TimeSpan.FromMinutes(1) }] });
        _a.F.Time.Advance(TimeSpan.FromMinutes(1));
        Ui.Click(v.AllButton);
        Ui.Click(v.DeletedButton); // 換頁時清單自己更新，左側筆數也要跟上
        Assert.Equal(("0", 0), (v.DeletedCount.Text, v.Deleted.List.ItemCount));
    }
}
