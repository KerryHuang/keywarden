using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Keywarden.App.Broker;
using Keywarden.Core.Keys;
using Keywarden.Core.Transfer;
using Keywarden.Core.Vault;

namespace Keywarden.App;

/// <summary>各畫面共用的物件。</summary>
public sealed record Services(VaultController Vault, BrokerService Broker, ClipboardGuard Clipboard, StartupRegistration Startup, IFilePicker Files, TimeProvider Time, KdfParams ExportKdf, BackupScheduler Backups, UpdateService Updates);

public interface IFilePicker
{
    Task<string?> SaveAsync(TopLevel owner, string suggestedName);
    Task<string?> OpenAsync(TopLevel owner);
    Task<string?> FolderAsync(TopLevel owner);
    /// <summary>選一個備份的保管檔。</summary>
    Task<string?> OpenBackupAsync(TopLevel owner);
}

sealed class SystemFilePicker : IFilePicker
{
    public async Task<string?> SaveAsync(TopLevel owner, string suggestedName) =>
        (await owner.StorageProvider.SaveFilePickerAsync(new() { SuggestedFileName = suggestedName, ShowOverwritePrompt = true }))?.TryGetLocalPath();

    public Task<string?> OpenAsync(TopLevel owner) => OpenAsync(owner, T("keywarden 匯出檔或 CSV"), "*.kwx", "*.csv");
    public Task<string?> OpenBackupAsync(TopLevel owner) => OpenAsync(owner, T("keywarden 備份"), "*.kwv");

    static async Task<string?> OpenAsync(TopLevel owner, string name, params string[] patterns) =>
        (await owner.StorageProvider.OpenFilePickerAsync(new() { FileTypeFilter = [new(name) { Patterns = patterns }, FilePickerFileTypes.All] })).FirstOrDefault()?.TryGetLocalPath();

    public async Task<string?> FolderAsync(TopLevel owner) =>
        (await owner.StorageProvider.OpenFolderPickerAsync(new())).FirstOrDefault()?.TryGetLocalPath();
}

static class UserError
{
    /// <summary>可以直接告訴使用者的錯誤；其他例外是程式錯誤，不在這裡吞掉。</summary>
    public static bool TryDescribe(Exception e, out string text)
    {
        text = e switch
        {
            VaultRuleException or SealedFileException or ImportFormatException or KeyStoreException or UserKeyException or ClipboardBusyException => e.Message,
            IOException or UnauthorizedAccessException => T("無法讀寫檔案：{0}", e.Message),
            _ => "",
        };
        return text.Length > 0;
    }
}
