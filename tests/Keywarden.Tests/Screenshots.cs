using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.Threading;
using Keywarden.App.Views;

namespace Keywarden.Tests;

/// <summary>設 KEYWARDEN_SCREENSHOTS 為目錄時輸出各畫面，供人檢查版面。</summary>
public sealed class Screenshots : IDisposable
{
    readonly AppFixture _a = new();
    public void Dispose() => _a.Dispose();

    static void Shot(Window w, string name)
    {
        Dispatcher.UIThread.RunJobs();
        w.CaptureRenderedFrame()!.Save(Path.Combine(Environment.GetEnvironmentVariable("KEYWARDEN_SCREENSHOTS")!, name + ".png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }

    [AvaloniaTheory, InlineData("light"), InlineData("dark")]
    public async Task 輸出各畫面(string theme)
    {
        Assert.SkipWhen(Environment.GetEnvironmentVariable("KEYWARDEN_SCREENSHOTS") is null, "沒有指定輸出目錄");
        Avalonia.Application.Current!.RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        _a.Show();
        Shot(_a.Window, $"{theme}-create");
        _a.Window.CloseForExit();
        _a.Vault.JustCreated = true;
        var v = await _a.ShowUnlocked(_a.F.Entry("資料庫", "PRD", "sql-prd-01.example.internal", "app_rw", description: "主系統正式庫，唯讀請改用 app_reader"), _a.F.Entry(account: "app_reader"),
            _a.F.Entry("NP", "Dev", "https://np.example/login", "tester"), _a.F.Entry("OL", "PRD", "", "svc_ol", ""));
        Shot(_a.Window, $"{theme}-list");
        Ui.Click(Ui.Button(v.EntryList, "編輯"));
        Shot(Ui.Dialog<EntryEditor>(_a.Window), $"{theme}-editor");
        Ui.Dialog<EntryEditor>(_a.Window).Close();
        Ui.Click(v.ExportButton);
        Ui.Dialog<ExportDialog>(_a.Window).CsvOption.IsChecked = true;
        Shot(Ui.Dialog<ExportDialog>(_a.Window), $"{theme}-export");
        Ui.Dialog<ExportDialog>(_a.Window).Close();
        _a.Files.OpenPath = _a.F.Dir.Write("in.csv", "名稱,環境,主機,帳號,密碼,說明\nNP,Dev,https://np.example/login,tester,p,\nNP,UAT,h,a,p,\n,Dev,h,a,p,\n");
        Ui.Click(v.ImportButton);
        Shot(Ui.Dialog<ImportDialog>(_a.Window), $"{theme}-import");
        Ui.Dialog<ImportDialog>(_a.Window).Close();
        v.Tabs.SelectedIndex = 1;
        Shot(_a.Window, $"{theme}-settings");
    }
}
