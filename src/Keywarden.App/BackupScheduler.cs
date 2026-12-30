using Keywarden.Core.Vault;

namespace Keywarden.App;

/// <param name="Error">最近一次失敗的原因；之後成功就變回 null。</param>
public sealed record BackupStatus(string Folder, DateTimeOffset? LastSuccess, string? Error);

/// <summary>把另存備份寫到一個位置，例如 <see cref="BackupCopies.Write"/>。</summary>
public delegate void WriteBackup(string folder, byte[] vault, DateTimeOffset readAt, IReadOnlyCollection<string> retired);

/// <summary>
/// 存檔、解鎖後把保管檔另存到使用者選的位置，失敗時每小時重試。所有成員都在 UI 執行緒呼叫，讀寫在背景。
/// 各位置互不等待；網路磁碟可能卡住很久，結束程式也不等。
/// </summary>
public sealed class BackupScheduler : IDisposable
{
    static readonly TimeSpan Retry = TimeSpan.FromHours(1), Unresponsive = TimeSpan.FromMinutes(10);

    sealed class Location(string folder)
    {
        public BackupStatus Status = new(folder, null, null);
        public DateTimeOffset? Started;
        public bool Again;
        /// <summary>使用者已移除，但寫入還沒結束。留著才能在重新加入時接續，不會有兩個寫入先後顛倒。</summary>
        public bool Removed;
    }

    readonly VaultController _vault;
    readonly WriteBackup _write;
    readonly string _dataDirectory;
    readonly TimeProvider _time;
    readonly List<Location> _locations;
    readonly ITimer _timer;
    bool _disposed;

    /// <param name="post">把計時器的回呼送回 UI 執行緒。</param>
    public BackupScheduler(VaultController vault, WriteBackup write, string dataDirectory, TimeProvider time, Action<Action>? post = null)
    {
        (_vault, _write, _dataDirectory, _time) = (vault, write, dataDirectory, time);
        _locations = [.. vault.Settings.BackupFolders.Select(f => new Location(f))];
        vault.Saved += Request;
        vault.StateChanged += OnStateChanged;
        _timer = time.CreateTimer(_ => (post ?? (a => a()))(RetryFailed), null, Retry, Retry);
    }

    public IReadOnlyList<BackupStatus> Status => [.. Active.Select(l => l.Status)];
    IEnumerable<Location> Active => _locations.Where(l => !l.Removed);

    public event Action? Changed;

    public void Request() { foreach (var location in Active.ToList()) _ = RunAsync(location); }

    /// <summary>加入後立即在背景備份一次，結果在 <see cref="Status"/>。不讓畫面等待：卡住時上鎖後的畫面會一直留在記憶體。</summary>
    public void Add(string folder)
    {
        folder = Normalize(folder);
        if (Active.Any(l => Same(l.Status.Folder, folder))) throw new VaultRuleException(T("這個資料夾已經在清單裡"));
        var data = Normalize(_dataDirectory);
        if (Same(folder, data) || folder.StartsWith(data + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new VaultRuleException(T("不能選 keywarden 自己的資料目錄"));
        _vault.UpdateSettings(_vault.Settings with { BackupFolders = [.. _vault.Settings.BackupFolders, folder] });
        var location = _locations.Find(l => Same(l.Status.Folder, folder));
        if (location is null) _locations.Add(location = new(folder));
        else (location.Removed, location.Status) = (false, new(folder, null, null));
        Changed?.Invoke();
        _ = RunAsync(location);
    }

    /// <summary>不刪除已備份的檔案。</summary>
    public void Remove(string folder)
    {
        _vault.UpdateSettings(_vault.Settings with { BackupFolders = [.. _vault.Settings.BackupFolders.Where(f => f != folder)] });
        foreach (var location in Active.Where(l => l.Status.Folder == folder).ToList())
            if (location.Started is null) _locations.Remove(location); else location.Removed = true;
        Changed?.Invoke();
    }

    static string Normalize(string folder) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
    // Windows 與 macOS 預設都不分大小寫
    static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    void OnStateChanged() { if (_vault.State == VaultState.Unlocked) Request(); }

    void RetryFailed()
    {
        foreach (var location in Active.ToList())
            if (location.Started is { } started)
            {
                if (_time.GetUtcNow() - started >= Unresponsive) Report(location, location.Status with { Error = T("沒有回應") });
            }
            else if (location.Status.Error is not null) _ = RunAsync(location);
    }

    async Task RunAsync(Location location)
    {
        // 執行中又有新的要求時，結束後再補一次就好
        if (location.Started is not null) { location.Again = true; return; }
        do
        {
            location.Again = false;
            location.Started = _time.GetUtcNow();
            string? error = null;
            try
            {
                var (content, readAt) = await _vault.ReadSealedAsync();
                var (folder, retired) = (location.Status.Folder, _vault.Settings.RetiredKeys);
                await Task.Run(() => _write(folder, content, readAt, retired));
            }
            // 背景工作，任何失敗都只影響這個位置；例外訊息只有路徑，沒有內容
            catch (Exception e) { error = UserError.TryDescribe(e, out var text) ? text : e.Message; }
            location.Started = null;
            Report(location, location.Status with { Error = error, LastSuccess = error is null ? _time.GetUtcNow() : location.Status.LastSuccess });
        }
        while (location.Again && !_disposed && !location.Removed);
        if (location.Removed) _locations.Remove(location);
    }

    void Report(Location location, BackupStatus status)
    {
        location.Status = status;
        if (!_disposed && !location.Removed) Changed?.Invoke();
    }

    public void Dispose()
    {
        _disposed = true;
        _vault.Saved -= Request;
        _vault.StateChanged -= OnStateChanged;
        _timer.Dispose();
    }
}
