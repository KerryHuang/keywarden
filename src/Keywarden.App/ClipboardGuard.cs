namespace Keywarden.App;

public interface IClipboardAccess
{
    /// <param name="secret">標記為機密，要求系統不納入剪貼簿歷史與雲端同步。</param>
    Task SetAsync(string text, bool secret);
    Task<string?> GetTextAsync();
    Task ClearAsync();
}

public sealed class ClipboardBusyException() : Exception("剪貼簿正被其他程式使用，請再試一次");

/// <summary>複製密碼後 30 秒清空剪貼簿；內容已換成別的就不動。</summary>
public sealed class ClipboardGuard(IClipboardAccess clipboard, TimeProvider time, Action<Func<Task>>? post = null)
{
    static readonly TimeSpan KeepFor = TimeSpan.FromSeconds(30), RetryDelay = TimeSpan.FromMilliseconds(100);
    string? _owned;
    ITimer? _timer;

    public async Task CopySecretAsync(string text)
    {
        await RetryAsync(() => clipboard.SetAsync(text, true));
        Forget();
        _owned = text;
        _timer = time.CreateTimer(_ => (post ?? (f => _ = f()))(ClearQuietlyAsync), null, KeepFor, Timeout.InfiniteTimeSpan);
    }

    public async Task CopyPlainAsync(string text)
    {
        await RetryAsync(() => clipboard.SetAsync(text, false));
        Forget();
    }

    public async Task ClearIfOwnedAsync()
    {
        var owned = _owned;
        Forget();
        if (owned is not null && await clipboard.GetTextAsync() == owned) await RetryAsync(clipboard.ClearAsync);
    }

    async Task ClearQuietlyAsync()
    {
        try { await ClearIfOwnedAsync(); }
        catch (Exception) { /* 背景清除失敗沒有可顯示的地方；使用者下次複製會蓋掉 */ }
    }

    void Forget()
    {
        _timer?.Dispose();
        (_timer, _owned) = (null, null);
    }

    async Task RetryAsync(Func<Task> action)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { await action(); return; }
            catch (Exception) when (attempt < 3) { await Task.Delay(RetryDelay, time); }
            catch (Exception) { throw new ClipboardBusyException(); }
        }
    }
}
