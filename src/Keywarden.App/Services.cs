using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Keywarden.App.Broker;
using Keywarden.Core.Keys;
using Keywarden.Core.Transfer;
using Keywarden.Core.Vault;

namespace Keywarden.App;

/// <summary>各畫面共用的物件。</summary>
public sealed record Services(VaultController Vault, BrokerService Broker, ClipboardGuard Clipboard, StartupRegistration Startup, IFilePicker Files, TimeProvider Time, KdfParams ExportKdf);

public interface IFilePicker
{
    Task<string?> SaveAsync(TopLevel owner, string suggestedName);
    Task<string?> OpenAsync(TopLevel owner);
}

sealed class SystemFilePicker : IFilePicker
{
    public async Task<string?> SaveAsync(TopLevel owner, string suggestedName) =>
        (await owner.StorageProvider.SaveFilePickerAsync(new() { SuggestedFileName = suggestedName, ShowOverwritePrompt = true }))?.TryGetLocalPath();

    public async Task<string?> OpenAsync(TopLevel owner) =>
        (await owner.StorageProvider.OpenFilePickerAsync(new()
        {
            FileTypeFilter = [new(T("keywarden 匯出檔或 CSV")) { Patterns = ["*.kwx", "*.csv"] }, FilePickerFileTypes.All],
        })).FirstOrDefault()?.TryGetLocalPath();
}

static class UserError
{
    /// <summary>可以直接告訴使用者的錯誤；其他例外是程式錯誤，不在這裡吞掉。</summary>
    public static bool TryDescribe(Exception e, out string text)
    {
        text = e switch
        {
            VaultRuleException or SealedFileException or ImportFormatException or KeyStoreException or ClipboardBusyException => e.Message,
            IOException or UnauthorizedAccessException => T("無法讀寫檔案：{0}", e.Message),
            _ => "",
        };
        return text.Length > 0;
    }
}
