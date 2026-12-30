using System.Security.Cryptography;
using Keywarden.Core;
using Keywarden.Core.Broker;
using Keywarden.Core.Keys;
using Keywarden.Core.Vault;

namespace Keywarden.App;

public enum VaultState { Missing, Locked, Unlocked }

/// <summary>
/// 保管解鎖狀態的唯一位置。所有成員都在 UI 執行緒呼叫，只有金鑰推導在背景執行；
/// <paramref name="post"/> 把閒置計時器的回呼送回 UI 執行緒。
/// </summary>
public sealed class VaultController(VaultStore store, IKeyStore keys, SettingsStore settings, TimeProvider time, Action<Action>? post = null) : IDisposable
{
    // session 的寫入、還原、釋放與背景工作一次只能有一個
    readonly Lock _gate = new();
    VaultSession? _session;
    ITimer? _idle;
    int _lockRequests;
    readonly List<Action<VaultSession>> _pendingAudit = [];
    // 金鑰中心可能等使用者回應很久；寫入、刪除與「記住」設定要一起完成，不能交錯
    readonly SemaphoreSlim _keysGate = new(1);

    public event Action? StateChanged;

    /// <summary>要求上鎖時觸發，即使本來就鎖著；畫面藉此清掉輸入到一半的主密碼。</summary>
    public event Action? LockRequested;

    /// <summary>設定已保存。</summary>
    public event Action? SettingsChanged;

    public VaultState State => _session is not null ? VaultState.Unlocked : store.Exists ? VaultState.Locked : VaultState.Missing;

    /// <summary>上鎖時為 null。</summary>
    public VaultData? Data => _session?.Data;

    public Settings Settings => settings.Current;

    public void UpdateSettings(Settings value)
    {
        settings.Save(value);
        Touch();
        SettingsChanged?.Invoke();
    }

    /// <summary>保管檔的內容或主密碼已變更並寫入檔案。</summary>
    public event Action? Saved;

    /// <summary>已還原成備份的內容。</summary>
    public event Action? Restored;

    /// <summary>剛建立、還沒看過備份提醒。</summary>
    public bool JustCreated { get; set; }

    public Task CreateAsync(string password)
    {
        JustCreated = true;
        return OpenAsync(() => store.Create(password));
    }

    public async Task UnlockAsync(string password)
    {
        await OpenAsync(() => store.Unlock(password));
        // 金鑰可能剛因不符而刪除（例如還原過備份），趁這次補回；失敗不影響使用
        if (_session is not null && Settings.RememberComputer)
            try { await RefreshKeyAsync(_session); } catch (KeyStoreException) { }
    }

    /// <summary>沒開啟記住、讀不到金鑰或金鑰不符時回傳 false，改請使用者輸入主密碼。</summary>
    public async Task<bool> TryUnlockRememberedAsync()
    {
        if (!Settings.RememberComputer) return false;
        // 鑰匙圈可能跳出系統詢問而等很久；等待期間要求上鎖就不能再解鎖
        var requests = _lockRequests;
        byte[]? key;
        try { key = await Task.Run(keys.Load); } catch (KeyStoreException) { return false; }
        if (key is null) return false;
        try
        {
            await OpenAsync(() => store.UnlockWithKey(key), requests);
            return _session is not null;
        }
        catch (SealedFileException)
        {
            try { await Task.Run(keys.Delete); } catch (KeyStoreException) { }
            return false;
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    public async Task SetRememberAsync(bool remember)
    {
        var session = Session;
        await _keysGate.WaitAsync();
        try
        {
            if (remember) await StoreKeyAsync(session); else await Task.Run(keys.Delete);
            try { UpdateSettings(Settings with { RememberComputer = remember }); }
            catch when (remember)
            {
                // 畫面會顯示「未記住」，系統裡就不能留著可用的金鑰
                await Task.Run(keys.Delete);
                throw;
            }
        }
        finally { _keysGate.Release(); }
    }

    /// <returns>需要告訴使用者的提示；null 表示全部完成。</returns>
    public async Task<string?> ChangePasswordAsync(string current, string next)
    {
        var session = Session;
        PasswordRule.Check(next);
        var retired = await InBackground(s => s.VerifyPassword(current) ? s.KeyId : throw new VaultRuleException(T("目前的主密碼不對")));
        // 變更前就記下：途中結束程式的話，下次解鎖仍會清掉另存位置的舊備份
        string? unrecorded = null;
        try { UpdateSettings(Settings with { RetiredKeys = [.. Settings.RetiredKeys.Append(retired).Distinct()] }); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { unrecorded = T("部分舊備份無法刪除，仍可用舊密碼開啟"); }
        var warning = await InBackground(s => s.ChangePassword(next, s.Data.PurgeExpired(time.GetUtcNow()))) ?? unrecorded;
        Saved?.Invoke();
        if (!Settings.RememberComputer || _session != session) return Describe(warning);
        try { await RefreshKeyAsync(session); return Describe(warning); }
        catch (KeyStoreException)
        {
            try { await Task.Run(keys.Delete); } catch (KeyStoreException) { }
            UpdateSettings(Settings with { RememberComputer = false });
            return Describe(string.Join(T("；"), new[] { warning, T("無法更新系統金鑰中心，已關閉「記住這台電腦」") }.OfType<string>()));
        }

        static string? Describe(string? problem) => problem is null ? null : T("主密碼已變更，但{0}", problem);
    }

    public Task<bool> VerifyPasswordAsync(string password) => InBackground(s => s.VerifyPassword(password));

    Task<T> InBackground<T>(Func<VaultSession, T> work)
    {
        var session = Session;
        Touch();
        return Task.Run(() =>
        {
            lock (_gate)
                try { return work(session); }
                catch (ObjectDisposedException) { throw new VaultRuleException(Lang.T("已上鎖，操作已取消")); }
        });
    }

    public IReadOnlyList<BackupInfo> ListBackups() => store.ListBackups();

    /// <summary>還原後一律上鎖，請使用者重新解鎖。</summary>
    public void RestoreBackup(BackupInfo backup) => Restore(() => store.RestoreBackup(backup));

    /// <summary>檔案可能在雲端還沒下載，先在背景讀完再還原。</summary>
    public async Task RestoreFileAsync(string path)
    {
        var content = await Task.Run(() => File.ReadAllBytes(path));
        Restore(() => store.Restore(content));
    }

    void Restore(Action restore)
    {
        lock (_gate)
        {
            restore();
            _lockRequests++; // 還在等金鑰推導的解鎖拿到的是還原前的內容，要作廢
            CloseSession();
        }
        Restored?.Invoke();
        StateChanged?.Invoke();
    }

    public string BackupDirectory => store.BackupDirectory;

    /// <summary>加密的保管檔與讀取時間；在鎖內讀，不會和存檔相撞。</summary>
    public Task<(byte[] Content, DateTimeOffset ReadAt)> ReadSealedAsync() => Task.Run(() => { lock (_gate) return (store.ReadSealed(), time.GetUtcNow()); });

    /// <summary>使用紀錄，舊到新。</summary>
    public IReadOnlyList<AuditRecord> ReadAudit() { lock (_gate) return Session.ReadAudit(); }

    /// <summary>
    /// 給程式與 AI 的要求讀取。上鎖但已記住這台電腦時暫時開啟，不改變畫面的上鎖狀態；沒有記住時回傳 null。
    /// 不算使用者操作，不延後自動上鎖。
    /// </summary>
    public Task<VaultData?> ReadAsync() => UseAsync(s => s.Data);

    /// <summary>寫入使用紀錄；目前無法開啟時先保留，下次解鎖補寫。</summary>
    /// <returns>是否已經寫入。</returns>
    public async Task<bool> AuditAsync(Action<VaultSession> write)
    {
        if (await UseAsync(s => { write(s); return write; }) is not null) return true;
        _pendingAudit.Add(write);
        return false;
    }

    async Task<T?> UseAsync<T>(Func<VaultSession, T> work) where T : class
    {
        if (_session is { } session)
            try { return await Task.Run(() => { lock (_gate) return work(session); }); }
            catch (ObjectDisposedException) { /* 剛好上鎖，改走記住的金鑰 */ }
        if (!Settings.RememberComputer) return null;
        byte[]? key;
        try { key = await Task.Run(keys.Load); } catch (KeyStoreException) { return null; }
        if (key is null) return null;
        try
        {
            return await Task.Run(() =>
            {
                lock (_gate)
                {
                    using var opened = store.UnlockWithKey(key);
                    return work(opened);
                }
            });
        }
        catch (SealedFileException) { return null; }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    void WritePendingAudit(VaultSession session)
    {
        lock (_gate)
            try { while (_pendingAudit.Count > 0) { _pendingAudit[0](session); _pendingAudit.RemoveAt(0); } }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* 不能擋住解鎖；沒寫成的留到下次 */ }
    }

    void PurgeExpired(VaultSession session)
    {
        lock (_gate)
            try
            {
                if (_session != session) return; // 等鎖的期間可能已還原備份而上鎖
                var data = session.Data.PurgeExpired(time.GetUtcNow());
                if (!ReferenceEquals(data, session.Data)) session.Save(data);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* 不能擋住解鎖；畫面不顯示過期的，下次再清 */ }
    }

    public void Save(VaultData data)
    {
        Touch();
        lock (_gate) Session.Save(data.PurgeExpired(time.GetUtcNow()));
        Saved?.Invoke();
    }

    public void Lock()
    {
        _lockRequests++;
        LockRequested?.Invoke();
        if (_session is null) return;
        CloseSession();
        StateChanged?.Invoke();
    }

    /// <summary>等待背景工作，上鎖時就不再等並丟 <see cref="OperationCanceledException"/>；工作可能卡很久，不能讓它留住已解密的畫面。</summary>
    public async Task<T> WhileUnlocked<T>(Task<T> work)
    {
        using var locked = new CancellationTokenSource();
        void OnStateChanged() { if (State != VaultState.Unlocked) locked.Cancel(); }
        StateChanged += OnStateChanged;
        try { OnStateChanged(); return await work.WaitAsync(locked.Token); }
        finally { StateChanged -= OnStateChanged; }
    }

    /// <summary>使用者有操作，重新計算閒置時間。</summary>
    public void Touch() => _idle?.Change(TimeSpan.FromMinutes(Settings.AutoLockMinutes), Timeout.InfiniteTimeSpan);

    VaultSession Session => _session ?? throw new InvalidOperationException(T("已上鎖"));

    Task OpenAsync(Func<VaultSession> open) => OpenAsync(open, _lockRequests);

    /// <param name="requests">開始解鎖時的上鎖要求次數。</param>
    async Task OpenAsync(Func<VaultSession> open, int requests)
    {
        if (_session is not null) throw new InvalidOperationException(T("已經解鎖"));
        // 開啟時可能會寫回檔案（還原後清授權），不能和還原交錯
        var session = await Task.Run(() => { lock (_gate) return open(); });
        // 推導金鑰的期間電腦可能已鎖定，以上鎖要求為準
        if (requests != _lockRequests || _session is not null) { session.Dispose(); return; }
        _session = session;
        WritePendingAudit(session);
        PurgeExpired(session);
        _idle = time.CreateTimer(_ => (post ?? (a => a()))(Lock), null, TimeSpan.FromMinutes(Settings.AutoLockMinutes), Timeout.InfiniteTimeSpan);
        StateChanged?.Invoke();
    }

    /// <summary>更新已記住的金鑰；等待期間使用者取消記住就不寫。</summary>
    async Task RefreshKeyAsync(VaultSession session)
    {
        await _keysGate.WaitAsync();
        try { if (Settings.RememberComputer && _session == session) await StoreKeyAsync(session); }
        finally { _keysGate.Release(); }
    }

    /// <summary>先複製金鑰再到背景寫入，途中上鎖不影響。</summary>
    async Task StoreKeyAsync(VaultSession session)
    {
        byte[] key;
        lock (_gate) key = session.CopyDataKey();
        try { await Task.Run(() => keys.Save(key)); }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    void CloseSession()
    {
        _idle?.Dispose();
        _idle = null;
        var session = _session;
        _session = null;
        lock (_gate) session?.Dispose();
    }

    public void Dispose() => CloseSession();
}
