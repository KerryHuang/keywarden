using Avalonia.Input;
using Avalonia.Input.Platform;

namespace Keywarden.App;

/// <summary>系統剪貼簿；機密內容加上各平台「不要記錄」的標記。</summary>
sealed class SystemClipboard(Func<IClipboard> clipboard) : IClipboardAccess
{
    // Windows 剪貼簿歷史與雲端同步看這三個格式；第一個只看有沒有出現，後兩個是 DWORD 0
    static readonly DataFormat<byte[]>[] WindowsMarks =
        [.. new[] { "ExcludeClipboardContentFromMonitorProcessing", "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" }.Select(DataFormat.CreateBytesPlatformFormat)];
    // macOS 剪貼簿管理程式共用的慣例，見 nspasteboard.org
    static readonly DataFormat<byte[]> MacMark = DataFormat.CreateBytesPlatformFormat("org.nspasteboard.ConcealedType");

    public Task SetAsync(string text, bool secret)
    {
        var item = new DataTransferItem();
        item.SetText(text);
        if (secret && OperatingSystem.IsWindows()) foreach (var mark in WindowsMarks) item.Set(mark, new byte[4]);
        if (secret && OperatingSystem.IsMacOS()) item.Set(MacMark, []);
        var data = new DataTransfer();
        data.Add(item);
        return clipboard().SetDataAsync(data);
    }

    public Task<string?> GetTextAsync() => clipboard().TryGetTextAsync();
    public Task ClearAsync() => clipboard().ClearAsync();
}
