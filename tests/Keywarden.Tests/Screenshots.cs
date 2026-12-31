using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Avalonia.Threading;
using Keywarden.App;
using Keywarden.App.Views;
using Keywarden.Core;

namespace Keywarden.Tests;

/// <summary>設 KEYWARDEN_SCREENSHOTS 為目錄時輸出各畫面，供人檢查版面。</summary>
[Collection(LanguageCollection.Name)]
public sealed class Screenshots : IDisposable
{
    readonly AppFixture _a = new();
    public void Dispose()
    {
        _a.Dispose();
        Lang.Use(Language.Chinese, CultureInfo.InvariantCulture);
        Avalonia.Application.Current!.RequestedThemeVariant = ThemeVariant.Default;
    }

    static void Shot(Window w, string name)
    {
        Dispatcher.UIThread.RunJobs();
        w.CaptureRenderedFrame()!.Save(Path.Combine(Environment.GetEnvironmentVariable("KEYWARDEN_SCREENSHOTS")!, name + ".png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }

    [AvaloniaTheory, InlineData("light", "zh"), InlineData("dark", "zh"), InlineData("light", "en"), InlineData("dark", "en")]
    public async Task 輸出各畫面(string color, string language)
    {
        Assert.SkipWhen(Environment.GetEnvironmentVariable("KEYWARDEN_SCREENSHOTS") is null, "沒有指定輸出目錄");
        var theme = $"{language}-{color}";
        var settings = new Settings(Theme: color == "dark" ? Core.Theme.Dark : Core.Theme.Light, Language: language == "en" ? Language.English : Language.Chinese,
            BackupFolders: [Directory.CreateDirectory(_a.F.Dir["OneDrive"]).FullName, _a.F.Dir["NAS"]]);
        _a.F.Settings.Save(settings);
        Appearance.Apply(settings);
        _a.RestartBackups();
        _a.Show();
        Shot(_a.Window, $"{theme}-create");
        _a.Window.CloseForExit();
        _a.Vault.JustCreated = true;
        var v = await _a.ShowUnlocked(_a.F.Entry("資料庫", "PRD", "sql-prd-01.example.internal", "app_rw", description: "主系統正式庫，唯讀請改用 app_reader") with { Category = "資料庫" }, _a.F.Entry(account: "app_reader") with { Category = "資料庫" },
            _a.F.Entry("NP", "Dev", "https://np.example/login", "tester") with { Category = "網站" }, _a.F.Entry("OL", "PRD", "", "svc_ol", ""));
        Shot(_a.Window, $"{theme}-list");
        _a.Window.Width = 860;
        Shot(_a.Window, $"{theme}-list-narrow");
        _a.Window.Width = 1160;
        Ui.Click(Ui.Button(v.EntryList, Lang.T("編輯")));
        Shot(Ui.Dialog<EntryEditor>(_a.Window), $"{theme}-editor");
        Ui.Dialog<EntryEditor>(_a.Window).Close();
        Ui.Click(v.AddButton);
        Ui.Dialog<EntryEditor>(_a.Window).NameInput.Text = "NP";
        Dispatcher.UIThread.RunJobs();
        Ui.Click(Ui.Dialog<EntryEditor>(_a.Window).GenerateButton);
        Shot(Ui.Dialog<EntryEditor>(_a.Window), $"{theme}-add");
        Ui.Dialog<EntryEditor>(_a.Window).Close();
        Ui.Click(v.EntryList.GetVisualDescendants().OfType<Avalonia.Controls.Button>().First(b => b.Name == "CopyPassword"));
        Shot(_a.Window, $"{theme}-copied");
        Ui.Click(v.ExportButton);
        Ui.Dialog<ExportDialog>(_a.Window).CsvOption.IsChecked = true;
        Shot(Ui.Dialog<ExportDialog>(_a.Window), $"{theme}-export");
        Ui.Dialog<ExportDialog>(_a.Window).Close();
        _a.Files.OpenPath = _a.F.Dir.Write("in.csv", "名稱,環境,主機,帳號,密碼,說明\nNP,Dev,https://np.example/login,tester,p,\nNP,UAT,h,a,p,\n,Dev,h,a,p,\n");
        Ui.Click(v.ImportButton);
        Shot(Ui.Dialog<ImportDialog>(_a.Window), $"{theme}-import");
        Ui.Dialog<ImportDialog>(_a.Window).Close();
        var use = Keywarden.Core.Broker.UseRequest.For(_a.Vault.Data!.Entries[1], @"C:\Program Files\dotnet\dotnet.exe", ["run", "--project", "Report", "--title", "月 報"], @"C:\Work\demo", new Dictionary<string, string> { ["DB_USER"] = "account", ["DB_PASSWORD"] = "password" });
        await _a.Vault.AuditAsync(s => s.AppendAudit(new(_a.F.Time.GetUtcNow(), "Claude Code", use, Keywarden.Core.Broker.UseOutcome.Allowed, 0)));
        await _a.Vault.AuditAsync(s => s.AppendAudit(new(_a.F.Time.GetUtcNow(), "kw", use with { Environment = "PRD" }, Keywarden.Core.Broker.UseOutcome.Denied, null)));
        v.Tabs.SelectedIndex = 1;
        Shot(_a.Window, $"{theme}-audit");
        _a.Vault.Save(_a.Vault.Data!.Authorize(use, default));
        v.Tabs.SelectedIndex = 2;
        Shot(_a.Window, $"{theme}-authorizations");
        var approval = new ApprovalWindow(new("Claude Code", use, true, ["PRD", "Staging", "Dev"]), _a.F.Time);
        _ = approval.AskAsync(default);
        Dispatcher.UIThread.RunJobs();
        _a.F.Time.Advance(TimeSpan.FromSeconds(1.1));
        Shot(approval, $"{theme}-approval");
        approval.Close();
        v.Tabs.SelectedIndex = 0;
        Ui.Click(Ui.Button(v.EntryList, Lang.T("刪除")));
        _a.F.Time.Advance(TimeSpan.FromMinutes(1));
        Ui.Click(Ui.Button(v.EntryList, Lang.T("刪除")));
        Shot(_a.Window, $"{theme}-undo");
        Ui.Click(v.DeletedButton);
        _a.Window.Width = 860;
        Shot(_a.Window, $"{theme}-deleted-narrow");
        _a.Window.Width = 1160;
        Shot(_a.Window, $"{theme}-deleted");
        v.Tabs.SelectedIndex = 3;
        _a.Window.Height = 1700;
        await _a.Updates.CheckAsync();
        await Ui.Until(() => v.BackupFailure.IsVisible && _a.Services.Backups.Status.Any(s => s.LastSuccess is not null));
        Shot(_a.Window, $"{theme}-settings");
        await _a.Vault.EnableHelloAsync();
        _a.Window.Height = 760;
        _a.Vault.Lock();
        Shot(_a.Window, $"{theme}-hello");
        _a.F.UserKey.Fail = Keywarden.Core.Keys.UserKeyError.Canceled;
        _a.Window.PromptUnlock();
        await Ui.Until(() => _a.View<UnlockView>().ErrorText.IsVisible);
        Shot(_a.Window, $"{theme}-hello-canceled");
    }
}
