using Avalonia.Controls;
using Avalonia.Interactivity;
using Keywarden.Core.Vault;

namespace Keywarden.App.Views;

public sealed partial class UnlockView : UserControl
{
    enum Mode { Create, Password, Remembered, MissingWithBackup }

    readonly Services _services;
    readonly VaultController _vault;
    readonly IReadOnlyList<BackupInfo> _backups;
    Mode _mode;

    public UnlockView(Services services)
    {
        _services = services;
        var vault = _vault = services.Vault;
        _backups = vault.ListBackups();
        InitializeComponent();
        Update.Show(services.Updates);
        BackupList.ItemsSource = _backups.Select(b => b.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")).ToList();
        BackupList.SelectedIndex = 0;
        SetMode(vault.State == VaultState.Missing ? (_backups.Count > 0 ? Mode.MissingWithBackup : Mode.Create)
            : vault.HelloEnabled ? Mode.Remembered : Mode.Password);
        AttachedToVisualTree += (_, _) => { vault.LockRequested += ClearInputs; PasswordInput.Focus(); };
        DetachedFromVisualTree += (_, _) => { vault.LockRequested -= ClearInputs; ClearInputs(); };
    }

    void ClearInputs() => (PasswordInput.Text, RepeatInput.Text) = ("", "");

    void SetMode(Mode mode)
    {
        _mode = mode;
        (Heading.Text, Message.Text, SubmitButton.Content) = mode switch
        {
            Mode.Create => (T("建立保管檔"), T("設定主密碼，至少 12 字元。忘記主密碼就無法救回資料，沒有其他辦法，請另外妥善保存。"), T("建立")),
            Mode.Password => (T("keywarden 已上鎖"), T("輸入主密碼解鎖。"), T("解鎖")),
            Mode.Remembered => (T("keywarden 已上鎖"), T("這台電腦已記住金鑰。"), T("解鎖")),
            _ => (T("找不到保管檔，但有備份"), T("保管檔可能被移動或刪除。建議先從備份還原。"), ""),
        };
        PasswordPanel.IsVisible = mode is Mode.Create or Mode.Password;
        RepeatInput.IsVisible = mode == Mode.Create;
        SubmitButton.IsVisible = mode != Mode.MissingWithBackup;
        UsePasswordButton.IsVisible = mode == Mode.Remembered;
        CreateNewButton.IsVisible = mode == Mode.MissingWithBackup;
        BackupPanel.IsVisible = mode != Mode.Remembered;
        BackupPanel.Header = mode == Mode.Password ? T("檔案損壞？從備份還原") : T("已有備份？從備份還原");
        ReplaceHint.IsVisible = mode == Mode.Password;
        BackupListPanel.IsVisible = _backups.Count > 0;
        if (mode == Mode.MissingWithBackup) BackupPanel.IsExpanded = true;
        ShowError(null);
        PasswordInput.Focus();
    }

    public void ShowNotice(string text) => (NoticeText.Text, NoticeText.IsVisible) = (text, true);

    void ShowError(string? text) => (ErrorText.Text, ErrorText.IsVisible) = (text, text is not null);

    async void OnSubmit(object? sender, RoutedEventArgs e)
    {
        var password = PasswordInput.Text ?? "";
        if (_mode == Mode.Create && password != (RepeatInput.Text ?? "")) { ShowError(T("兩次輸入的密碼不同")); return; }
        ClearInputs();
        ShowError(null);
        IsEnabled = false;
        try
        {
            switch (_mode)
            {
                case Mode.Create: await _vault.CreateAsync(password); break;
                case Mode.Password: await _vault.UnlockAsync(password); break;
                case Mode.Remembered when await _vault.UnlockWithHelloAsync(true) != HelloResult.Unlocked:
                    SetMode(Mode.Password);
                    ShowError(T("無法使用這台電腦記住的金鑰，請輸入主密碼"));
                    break;
            }
        }
        catch (Exception ex) when (UserError.TryDescribe(ex, out var text)) { ShowError(text); }
        finally { IsEnabled = true; }
        PasswordInput.Focus();
    }

    void OnUsePassword(object? sender, RoutedEventArgs e) => SetMode(Mode.Password);
    void OnCreateNew(object? sender, RoutedEventArgs e) => SetMode(Mode.Create);

    void OnRestore(object? sender, RoutedEventArgs e)
    {
        if (BackupList.SelectedIndex < 0) return;
        try { _vault.RestoreBackup(_backups[BackupList.SelectedIndex]); }
        catch (Exception ex) when (UserError.TryDescribe(ex, out var text)) { ShowError(text); }
    }

    async void OnRestoreFile(object? sender, RoutedEventArgs e)
    {
        if (await _services.Files.OpenBackupAsync(TopLevel.GetTopLevel(this)!) is not { } path) return;
        ShowError(null);
        IsEnabled = false;
        try { await _vault.RestoreFileAsync(path); }
        catch (Exception ex) when (UserError.TryDescribe(ex, out var text)) { ShowError(text); }
        finally { IsEnabled = true; }
    }
}
