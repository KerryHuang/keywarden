using Avalonia.Interactivity;
using Keywarden.Core;
using Keywarden.Core.Transfer;
using Keywarden.Core.Vault;

namespace Keywarden.App.Views;

public sealed partial class ExportDialog : DialogWindow
{
    readonly Services _services;

    public ExportDialog(Services services)
    {
        _services = services;
        InitializeComponent();
        Track(services.Vault);
        Opened += (_, _) => MasterInput.Focus();
    }

    bool Csv => CsvOption.IsChecked == true;

    void OnFormatChanged(object? sender, RoutedEventArgs e) => (CsvWarning.IsVisible, FilePasswordPanel.IsVisible) = (Csv, !Csv);

    void ShowError(string? text) => (ErrorText.Text, ErrorText.IsVisible) = (text, text is not null);

    async void OnExport(object? sender, RoutedEventArgs e)
    {
        ShowError(null);
        var (csv, password) = (Csv, FilePasswordInput.Text ?? "");
        IsEnabled = false;
        try
        {
            if (!csv)
            {
                PasswordRule.Check(password);
                if (password != (FileRepeatInput.Text ?? "")) { ShowError(T("兩次輸入的密碼不同")); return; }
            }
            if (!await _services.Vault.VerifyPasswordAsync(MasterInput.Text ?? "")) { ShowError(T("主密碼不對")); return; }
            if (IsClosed) return;
            var name = $"keywarden-{_services.Time.GetLocalNow():yyyyMMdd}" + (csv ? ".csv" : ".kwx");
            // 選位置的期間可能自動上鎖
            if (await _services.Files.SaveAsync(this, name) is not { } path || IsClosed || _services.Vault.Data is not { } data) return;
            var kdf = _services.ExportKdf;
            var written = await Task.Run(() =>
            {
                var content = csv ? CsvTransfer.Write(data) : EncryptedExport.Write(data, password, kdf);
                if (IsClosed) return false;
                AtomicFile.Write(path, content);
                return true;
            });
            if (!written) return;
            Close(T("已匯出 {0} 筆到 {1}", data.Entries.Length, path));
        }
        catch (Exception ex) when (UserError.TryDescribe(ex, out var text)) { ShowError(text); }
        finally { IsEnabled = true; }
    }

    void OnCancel(object? sender, RoutedEventArgs e) => Close();
}
