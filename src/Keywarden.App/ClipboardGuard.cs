namespace Keywarden.App;

public interface IClipboardAccess
{
    /// <param name="secret">標記為機密，要求系統不納入剪貼簿歷史與雲端同步。</param>
    Task SetAsync(string text, bool secret);
    Task<string?> GetTextAsync();
    Task ClearAsync();
}

public sealed class ClipboardBusyException() : Exception(T("剪貼簿正被其他程式使用，請再試一次"));

/// <summary>複製密碼後 30 秒清空剪貼簿；內容已換成別的就不動。</summary>
public sealed class ClipboardGuard(IClipboardAccess clipboard, TimeProvider time, Action<Func<Task>>? post = null)
{
    static readonly TimeSpan KeepFor = TimeSpan.FromSeconds(30), RetryDelay = TimeSpan.FromMilliseconds(100), RetryClear = TimeSpan.FromSeconds(1);
    int _copy; // 每次複製或放棄都換號，晚到的清除靠它認出自己已過期
    string? _owned;
    ITimer? _timer;

    public async Task CopySecretAsync(string text)
    {
        await RetryAsync(() => clipboard.SetAsync(text, true));
        Forget();
        _owned = text;
        ClearAfter(KeepFor);
    }

    public async Task CopyPlainAsync(string text)
    {
        await RetryAsync(() => clipboard.SetAsync(text, false));
        Forget();
    }

    public async Task ClearIfOwnedAsync()
    {
        if (_owned is not { } owned) return;
        var copy = _copy;
        await RetryAsync(async () => { if (await clipboard.GetTextAsync() == owned && copy == _copy) await clipboard.ClearAsync(); });
        if (copy == _copy) Forget();
    }

    void ClearAfter(TimeSpan delay)
    {
        var copy = _copy;
        _timer?.Dispose();
        _timer = time.CreateTimer(_ => (post ?? (f => _ = f()))(() => ClearQuietlyAsync(copy)), null, delay, Timeout.InfiniteTimeSpan);
    }

    async Task ClearQuietlyAsync(int copy)
    {
        if (copy != _copy) return;
        try { await ClearIfOwnedAsync(); }
        catch (ClipboardBusyException) { if (copy == _copy) ClearAfter(RetryClear); } // 電腦鎖定時無法存取剪貼簿，解鎖後要補清
    }

    void Forget()
    {
        _copy++;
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
