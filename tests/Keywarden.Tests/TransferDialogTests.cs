using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Keywarden.App.Views;
using Keywarden.Core.Transfer;
using Keywarden.Core.Vault;

namespace Keywarden.Tests;

public sealed class TransferDialogTests : IDisposable
{
    const string FilePassword = "file password 1";
    readonly AppFixture _a = new();
    public void Dispose() => _a.Dispose();

    async Task<ExportDialog> OpenExport()
    {
        var v = await _a.ShowUnlocked(_a.F.Entry());
        Ui.Click(v.ExportButton);
        return Ui.Dialog<ExportDialog>(_a.Window);
    }

    async Task<ImportDialog> OpenImport(string csvRows, params CredentialEntry[] existing)
    {
        var v = await _a.ShowUnlocked(existing);
        _a.Files.OpenPath = _a.F.Dir.Write("in.csv", "名稱,環境,主機,帳號,密碼,說明\n" + csvRows);
        Ui.Click(v.ImportButton);
        await Ui.Until(() => _a.Window.OwnedWindows.Count == 1);
        return Ui.Dialog<ImportDialog>(_a.Window);
    }

    [AvaloniaTheory, InlineData(false), InlineData(true)]
    public async Task 兩種匯出都要正確的主密碼(bool csv)
    {
        var d = await OpenExport();
        _a.Files.SavePath = _a.F.Dir["out.bin"];
        (csv ? d.CsvOption : d.EncryptedOption).IsChecked = true;
        (d.FilePasswordInput.Text, d.FileRepeatInput.Text) = (FilePassword, FilePassword);
        d.MasterInput.Text = "wrong password!";
        Ui.Click(d.ExportButton);
        await Ui.Until(() => d.ErrorText.IsVisible);
        Assert.Contains("主密碼不對", d.ErrorText.Text);
        Assert.False(File.Exists(_a.Files.SavePath));
        d.MasterInput.Text = VaultFixture.Password;
        Ui.Click(d.ExportButton);
        await Ui.Until(() => File.Exists(_a.Files.SavePath));
        var file = File.ReadAllBytes(_a.Files.SavePath);
        var rows = csv ? CsvTransfer.Read(file).Rows : EncryptedExport.Read(file, FilePassword).Rows;
        Assert.Equal("zzsecret", Assert.Single(rows).Entry.Password);
        Assert.Empty(Directory.GetFiles(_a.F.Dir.Root, "*.tmp"));
    }

    [AvaloniaFact]
    public async Task 選CSV時警告內容是明文且不需檔案密碼()
    {
        var d = await OpenExport();
        Assert.True(d.EncryptedOption.IsChecked);
        Assert.False(d.CsvWarning.IsVisible);
        d.CsvOption.IsChecked = true;
        Assert.True(d.CsvWarning.IsVisible);
        Assert.Contains("明文", d.CsvWarning.Text);
        Assert.False(d.FilePasswordInput.IsEffectivelyVisible);
        _a.Files.SavePath = _a.F.Dir["out.csv"];
        d.MasterInput.Text = VaultFixture.Password;
        Ui.Click(d.ExportButton);
        await Ui.Until(() => _a.Window.OwnedWindows.Count == 0);
        Assert.Contains("zzsecret", File.ReadAllText(_a.Files.SavePath));
    }

    [AvaloniaTheory, InlineData("short", "short", "至少 12 字元"), InlineData(FilePassword, "file password 2", "兩次輸入的密碼不同")]
    public async Task 檔案密碼不合規則時不匯出(string password, string repeat, string error)
    {
        var d = await OpenExport();
        _a.Files.SavePath = _a.F.Dir["out.kwx"];
        (d.MasterInput.Text, d.FilePasswordInput.Text, d.FileRepeatInput.Text) = (VaultFixture.Password, password, repeat);
        Ui.Click(d.ExportButton);
        await Ui.Until(() => d.ErrorText.IsVisible);
        Assert.Contains(error, d.ErrorText.Text);
        Assert.False(File.Exists(_a.Files.SavePath));
    }

    [AvaloniaFact]
    public async Task 匯入預覽顯示三種筆數且取消不變更()
    {
        var d = await OpenImport("資料庫,Staging,db.example,app,p2,\nNP,Dev,h,a,p,\n,Dev,h,a,p,\n", _a.F.Entry());
        Assert.Contains("新增 1 筆、重複 1 筆、錯誤 1 筆", d.SummaryText.Text);
        Assert.Contains("第 4 列", d.ErrorList.Text);
        Ui.Click(d.CancelButton);
        Assert.Equal("zzsecret", Assert.Single(_a.Vault.Data!.Entries).Password);
    }

    [AvaloniaFact]
    public async Task 重複項目預設略過且可套用到其餘全部()
    {
        var d = await OpenImport("資料庫,Staging,db.example,app,p2,\nNP,Staging,db.example,app,p3,\n", _a.F.Entry(), _a.F.Entry("NP"));
        var rows = d.ConflictList.Items.Cast<ConflictRow>().ToList();
        Assert.All(rows, r => Assert.Equal(ConflictChoice.Skip, r.Choice));
        rows[0].ChoiceIndex = 1;
        await Ui.Until(() => d.ConflictList.ContainerFromIndex(0) is not null);
        Ui.Click(Ui.Button(d.ConflictList.ContainerFromIndex(0)!, "套用到其餘全部"));
        Ui.Click(d.ImportButton);
        Assert.Equal(["p2", "p3"], _a.Vault.Data!.Entries.Select(e => e.Password));
    }

    [AvaloniaFact]
    public async Task CSV匯入完成後提醒刪除原檔()
    {
        var d = await OpenImport("NP,Dev,h,a,p,\n");
        Ui.Click(d.ImportButton);
        Assert.Contains("刪除", _a.View<VaultView>().StatusText.Text);
        Assert.Contains("in.csv", _a.View<VaultView>().StatusText.Text);
        Assert.Equal("NP", Assert.Single(_a.Vault.Data!.Entries).Name);
    }

    [AvaloniaFact]
    public async Task 沒有可匯入的項目時不能按匯入() => Assert.False((await OpenImport("")).ImportButton.IsEnabled);

    [AvaloniaFact]
    public async Task 格式錯誤的檔案顯示原因()
    {
        var v = await _a.ShowUnlocked();
        _a.Files.OpenPath = _a.F.Dir["big5.csv"];
        File.WriteAllBytes(_a.Files.OpenPath, [0xA6, 0x57, 0xBA, 0xD9]);
        Ui.Click(v.ImportButton);
        var d = Ui.Dialog<ImportDialog>(_a.Window);
        Assert.Contains("UTF-8", d.ErrorText.Text);
        Assert.False(d.ImportButton.IsEnabled);
    }

    [AvaloniaFact]
    public async Task 加密檔先輸入檔案密碼再預覽()
    {
        var v = await _a.ShowUnlocked();
        _a.Files.OpenPath = _a.F.Dir["in.kwx"];
        File.WriteAllBytes(_a.Files.OpenPath, EncryptedExport.Write(VaultData.CreateDefault().Upsert(_a.F.Entry()), FilePassword, new(8192, 1)));
        Ui.Click(v.ImportButton);
        var d = Ui.Dialog<ImportDialog>(_a.Window);
        d.FilePasswordInput.Text = "wrong password!";
        Ui.Click(d.OpenFileButton);
        await Ui.Until(() => d.ErrorText.IsVisible);
        d.FilePasswordInput.Text = FilePassword;
        Ui.Click(d.OpenFileButton);
        await Ui.Until(() => d.ImportButton.IsEnabled);
        Ui.Click(d.ImportButton);
        Assert.Single(_a.Vault.Data!.Entries);
        Assert.DoesNotContain("刪除", v.StatusText.Text);
    }

    [AvaloniaFact]
    public async Task 驗證主密碼途中上鎖就不再匯出()
    {
        var d = await OpenExport();
        _a.Files.SavePath = _a.F.Dir["out.csv"];
        d.CsvOption.IsChecked = true;
        d.MasterInput.Text = VaultFixture.Password;
        // 不用 Ui.Click：它會先跑完排隊的工作，上鎖就不在驗證途中了
        d.ExportButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(0, _a.Files.SaveCalls);
        _a.Vault.Lock();
        for (var i = 0; i < 30; i++) { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); await Task.Delay(10, TestContext.Current.CancellationToken); }
        Assert.Equal(0, _a.Files.SaveCalls);
        Assert.False(File.Exists(_a.Files.SavePath));
    }

    [AvaloniaFact]
    public async Task 匯入預覽中上鎖會清掉已讀入的內容()
    {
        var d = await OpenImport("資料庫,Staging,db.example,app,p2,\n", _a.F.Entry());
        Assert.True(d.HoldsContent);
        _a.Vault.Lock();
        Assert.False(d.HoldsContent);
        Assert.Null(d.ConflictList.ItemsSource);
    }
}
