using Avalonia.Controls;
using Avalonia.Interactivity;
using Keywarden.Core.Keys;
using Keywarden.Core.Vault;

namespace Keywarden.App.Views;

public sealed partial class UnlockView : UserControl
{
    enum Mode { Create, Password, Hello, Upgrade, Legacy, MissingWithBackup }

    readonly Services _services;
    readonly VaultController _vault;
    readonly IReadOnlyList<BackupInfo> _backups;
    Mode _mode;
    bool _choseMode; // 使用者自己選了主密碼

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
            : vault.HelloEnabled ? Mode.Hello : Mode.Password);
        if (vault.State == VaultState.Locked) ChooseMode();
        AttachedToVisualTree += (_, _) => { vault.LockRequested += ClearInputs; vault.HelloEnded += OnHelloEnded; vault.HelloWithdrawn += ShowClosing; PasswordInput.Focus(); };
        DetachedFromVisualTree += (_, _) => { vault.LockRequested -= ClearInputs; vault.HelloEnded -= OnHelloEnded; vault.HelloWithdrawn -= ShowClosing; ClearInputs(); };
    }

    /// <summary>要問系統有沒有 Hello 才知道的模式；等待期間使用者已開始輸入或改選就不切換。</summary>
    async void ChooseMode()
    {
        var before = _mode;
        var mode = await _vault.GetUnlockMethodAsync() switch
        {
            UnlockMethod.Hello => Mode.Hello,
            UnlockMethod.Upgrade => Mode.Upgrade,
            UnlockMethod.Legacy => Mode.Legacy,
            _ => Mode.Password,
        };
        if (mode != before && _mode == before && !_choseMode && string.IsNullOrEmpty(PasswordInput.Text)) SetMode(mode);
    }

    /// <summary>使用者打開了主視窗，直接開始驗證。</summary>
    internal void Prompt() { if (_mode == Mode.Hello) Verify(); }

    async void Verify()
    {
        ShowError(null);
        if (_vault.ClosingPrompt) ShowClosing();
        SubmitButton.IsEnabled = false;
        try { await _vault.UnlockWithHelloAsync(true); }
        catch (Exception ex) when (UserError.TryDescribe(ex, out var text)) { ShowError(text); }
        finally { SubmitButton.IsEnabled = true; }
    }

    void ShowClosing()
    {
        if (_mode is Mode.Hello or Mode.Upgrade) ShowError(T("先前的 {0} 視窗還開著，請先關閉它。", UserKeys.Name));
    }

    void OnHelloEnded(HelloResult result)
    {
        if (_mode is not (Mode.Hello or Mode.Upgrade)) return; // 已改用主密碼
        var text = result switch
        {
            HelloResult.Canceled => T("沒有完成驗證。可以再試一次，或改用主密碼。"),
            HelloResult.Unavailable => T("現在不能使用 {0}，請輸入主密碼", UserKeys.Name),
            HelloResult.Lost => _mode == Mode.Hello ? T("{0} 解鎖已失效，請輸入主密碼", UserKeys.Name) : T("無法使用這台電腦記住的金鑰，請輸入主密碼"),
            _ => null,
        };
        if (result == HelloResult.Lost) SetMode(Mode.Password);
        ShowError(text);
    }

    void ClearInputs() => (PasswordInput.Text, RepeatInput.Text) = ("", "");

    void SetMode(Mode mode)
    {
        _mode = mode;
        (Heading.Text, Message.Text, SubmitButton.Content) = mode switch
        {
            Mode.Create => (T("建立保管檔"), T("設定主密碼，至少 12 字元。忘記主密碼就無法救回資料，沒有其他辦法，請另外妥善保存。"), T("建立")),
            Mode.Password => (T("keywarden 已上鎖"), T("輸入主密碼解鎖。"), T("解鎖")),
            Mode.Hello => (T("keywarden 已上鎖"), T("用 {0} 驗證後解鎖。", UserKeys.Name), T("用 {0} 解鎖", UserKeys.Name)),
            Mode.Upgrade => (T("keywarden 已上鎖"), T("「記住這台電腦」已改成用 {0} 驗證本人。設定一次，之後都用它解鎖。", UserKeys.Name), T("改用 {0} 解鎖", UserKeys.Name)),
            Mode.Legacy => (T("keywarden 已上鎖"), T("這台電腦已記住金鑰，但沒有驗證本人。請確認你記得主密碼，或到系統設定啟用 {0}。", UserKeys.Name), T("解鎖")),
            _ => (T("找不到保管檔，但有備份"), T("保管檔可能被移動或刪除。建議先從備份還原。"), ""),
        };
        PasswordPanel.IsVisible = mode is Mode.Create or Mode.Password;
        RepeatInput.IsVisible = mode == Mode.Create;
        SubmitButton.IsVisible = mode != Mode.MissingWithBackup;
        UsePasswordButton.IsVisible = mode is Mode.Hello or Mode.Upgrade or Mode.Legacy;
        SubmitButton.IsEnabled = true;
        CreateNewButton.IsVisible = mode == Mode.MissingWithBackup;
        BackupPanel.IsVisible = !UsePasswordButton.IsVisible;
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
        if (_mode is Mode.Hello or Mode.Upgrade) { Verify(); return; }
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
                case Mode.Legacy when !await _vault.UnlockLegacyAsync():
                    SetMode(Mode.Password);
                    ShowError(T("無法使用這台電腦記住的金鑰，請輸入主密碼"));
                    break;
            }
        }
        catch (Exception ex) when (UserError.TryDescribe(ex, out var text)) { ShowError(text); }
        finally { IsEnabled = true; }
        PasswordInput.Focus();
    }

    void OnUsePassword(object? sender, RoutedEventArgs e) { _choseMode = true; SetMode(Mode.Password); }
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
