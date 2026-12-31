using System.Security.Cryptography;
using Keywarden.Core;
using Keywarden.Core.Broker;
using Keywarden.Core.Keys;
using Keywarden.Core.Vault;

namespace Keywarden.App;

public enum VaultState { Missing, Locked, Unlocked }

/// <param name="Upgrade">用 0.4.0 留下的舊金鑰設定 Hello，設好後解鎖。</param>
/// <param name="Legacy">這台電腦確定沒有 Hello，暫時照舊用舊金鑰解鎖。</param>
public enum UnlockMethod { Password, Hello, Upgrade, Legacy }

/// <param name="Lost">金鑰已失效，要輸入主密碼。</param>
/// <param name="Superseded">途中上鎖、還原，或提出要求的程式都已離開；這次驗證不算數。</param>
public enum HelloResult { Unlocked, Canceled, Lost, Unavailable, Superseded }

/// <param name="Offer">詢問要不要設定 Hello 解鎖。</param>
/// <param name="Renew">Hello 解鎖已失效，直接重新設定。</param>
public enum HelloFollowUp { Offer, Renew }

/// <summary>
/// 保管解鎖狀態的唯一位置。所有成員都在 UI 執行緒呼叫，只有金鑰推導在背景執行；
/// <paramref name="post"/> 把閒置計時器的回呼送回 UI 執行緒。
/// </summary>
public sealed class VaultController(VaultStore store, IKeyStore keys, HelloUnlock hello, SettingsStore settings, TimeProvider time, Action<Action>? post = null) : IDisposable
{
    // session 的寫入、還原、釋放與背景工作一次只能有一個
    readonly Lock _gate = new();
    VaultSession? _session;
    ITimer? _idle;
    int _lockRequests;
    readonly List<Action<VaultSession>> _pendingAudit = [];
    // 會等使用者驗證很久；設定、關閉與變更主密碼後的重新包住不能交錯
    readonly SemaphoreSlim _helloGate = new(1);
    Verification? _verifying;
    CancellationTokenSource? _setup;
    bool _helloLost, _legacyLost;

    /// <summary>進行中的一次解鎖驗證，同時要解鎖的都等這一個。</summary>
    sealed class Verification
    {
        public readonly CancellationTokenSource Cancel = new();
        public Task<HelloResult> Task = null!;
        public bool ByUser;
        public int Requests;
    }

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
        Withdraw(_verifying);
        await OpenAsync(() => store.Unlock(password));
        if (_session is not { } session) return;
        // 已證明記得主密碼，不需要再留著免驗證的舊金鑰
        var upgrade = Settings.RememberComputer && !HelloEnabled;
        await TryDropLegacyAsync();
        var followUp = _helloLost && HelloEnabled ? HelloFollowUp.Renew : upgrade ? HelloFollowUp.Offer : (HelloFollowUp?)null;
        if (followUp is null || await Task.Run(hello.Status) != UserKeyStatus.Available || _session != session) return;
        FollowUp?.Invoke(followUp.Value);
    }

    /// <summary>用主密碼解鎖後，畫面要接著處理的事。</summary>
    public event Action<HelloFollowUp>? FollowUp;

    public bool HelloEnabled => hello.Enabled;

    public Task<UserKeyStatus> GetHelloStatusAsync() => Task.Run(hello.Status);

    /// <summary>取消過一次驗證後為 false：之後的要求只顯示畫面，不再自己跳出驗證。</summary>
    public bool AutoPrompt { get; private set; } = true;
    public void ResetAutoPrompt() => AutoPrompt = true;

    public async Task<UnlockMethod> GetUnlockMethodAsync()
    {
        if (HelloEnabled) return _helloLost ? UnlockMethod.Password : UnlockMethod.Hello;
        if (!Settings.RememberComputer || _legacyLost) return UnlockMethod.Password;
        return await Task.Run(hello.Status) switch
        {
            UserKeyStatus.Available => UnlockMethod.Upgrade,
            UserKeyStatus.None => UnlockMethod.Legacy,
            _ => UnlockMethod.Password, // 可能只是暫時不能驗證，不能因此免驗證
        };
    }

    /// <summary>已作廢的驗證還沒結束；Windows 的驗證視窗只有使用者能關。</summary>
    public bool ClosingPrompt => _verifying is { Cancel.IsCancellationRequested: true };

    /// <summary>驗證本人後解鎖；已有驗證在進行就等同一個。</summary>
    /// <param name="byUser">使用者自己要解鎖。否則是程式或 AI 的要求，全部離開後這次驗證就作廢。</param>
    /// <param name="cancel">這個要求不再等待。</param>
    public async Task<HelloResult> UnlockWithHelloAsync(bool byUser, CancellationToken cancel = default)
    {
        var requests = _lockRequests;
        // 取消後系統的驗證視窗可能還開著，等它關閉才開下一個
        while (_verifying is { Cancel.IsCancellationRequested: true } old)
            try { await old.Task.WaitAsync(cancel); } catch (OperationCanceledException) { return HelloResult.Superseded; }
        if (requests != _lockRequests) return HelloResult.Superseded; // 等待時又上鎖
        if (_session is not null) return HelloResult.Unlocked;
        var verification = _verifying;
        if (verification is null)
        {
            _verifying = verification = new();
            verification.Task = VerifyAsync(verification);
            _ = NotifyAsync(verification.Task);
        }
        if (byUser) verification.ByUser = true; else verification.Requests++;
        try { return await verification.Task.WaitAsync(cancel); }
        catch (OperationCanceledException) { return HelloResult.Superseded; }
        finally { if (!byUser && --verification.Requests == 0 && !verification.ByUser) Withdraw(verification); }
    }

    /// <summary>驗證已作廢但視窗可能還開著，畫面要請使用者關閉。</summary>
    public event Action? HelloWithdrawn;

    void Withdraw(Verification? verification)
    {
        if (verification is null || verification != _verifying || ClosingPrompt) return;
        verification.Cancel.Cancel();
        HelloWithdrawn?.Invoke();
    }

    /// <summary>一次解鎖驗證結束；不論由誰發起，畫面都要說明結果。</summary>
    public event Action<HelloResult>? HelloEnded;

    async Task NotifyAsync(Task<HelloResult> verification)
    {
        // 例外由等待的人處理
        await verification.ContinueWith(_ => { }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        if (verification.IsCompletedSuccessfully) HelloEnded?.Invoke(await verification);
    }

    async Task<HelloResult> VerifyAsync(Verification verification)
    {
        await Task.Yield(); // 先讓呼叫的人登記是誰在等
        var (requests, cancel) = (_lockRequests, verification.Cancel.Token);
        byte[] key = [];
        try
        {
            var method = await GetUnlockMethodAsync();
            if (method is not (UnlockMethod.Hello or UnlockMethod.Upgrade)) return HelloResult.Unavailable;
            key = await Task.Run(() => method == UnlockMethod.Hello ? hello.Load(T("解鎖 keywarden"), cancel) : Upgrade(cancel));
            if (cancel.IsCancellationRequested) return HelloResult.Superseded;
            await OpenAsync(() => store.UnlockWithKey(key), requests, cancel);
            if (_session is null) return HelloResult.Superseded;
            await TryDropLegacyAsync();
            return HelloResult.Unlocked;
        }
        catch (UserKeyException e)
        {
            if (cancel.IsCancellationRequested) return HelloResult.Superseded;
            if (e.Error == UserKeyError.Canceled) AutoPrompt = false;
            _helloLost |= e.Error == UserKeyError.Lost && HelloEnabled;
            return Describe(e);
        }
        catch (SealedFileException)
        {
            if (cancel.IsCancellationRequested) return HelloResult.Superseded;
            if (HelloEnabled) _helloLost = true; else _legacyLost = true;
            return HelloResult.Lost;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            if (_verifying == verification) _verifying = null;
        }
    }

    /// <summary>確認舊金鑰有效後設定 Hello。舊金鑰等解鎖成功才刪除，中途停下來都還能再試。</summary>
    byte[] Upgrade(CancellationToken cancel)
    {
        byte[]? key;
        try { key = keys.Load(); } catch (KeyStoreException) { throw new UserKeyException(UserKeyError.Unavailable); }
        if (key is null) throw new SealedFileException("");
        try
        {
            lock (_gate) store.UnlockWithKey(key).Dispose();
            hello.Enable(key, SetupReason, cancel);
            return key;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(key);
            throw;
        }
    }

    static string SetupReason => T("設定用 {0} 解鎖 keywarden", UserKeys.Name);

    static HelloResult Describe(UserKeyException e) => e.Error switch
    {
        UserKeyError.Canceled => HelloResult.Canceled,
        UserKeyError.Lost => HelloResult.Lost,
        _ => HelloResult.Unavailable,
    };

    /// <summary>只給確定沒有 Hello 的電腦；不能用時回傳 false，改請使用者輸入主密碼。</summary>
    public async Task<bool> UnlockLegacyAsync()
    {
        var requests = _lockRequests;
        if (await GetUnlockMethodAsync() != UnlockMethod.Legacy) return false;
        byte[]? key;
        // 鑰匙圈可能跳出系統詢問而等很久；等待期間要求上鎖就不能再解鎖
        try { key = await Task.Run(keys.Load); } catch (KeyStoreException) { return false; }
        try
        {
            if (key is null) throw new SealedFileException("");
            await OpenAsync(() => store.UnlockWithKey(key), requests, CancellationToken.None);
            return _session is not null;
        }
        catch (SealedFileException) { _legacyLost = true; return false; }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    /// <summary>設定或重新設定，要通過驗證才算開啟；沒完成時是關閉的。</summary>
    public async Task<HelloResult> EnableHelloAsync()
    {
        var session = Session;
        await _helloGate.WaitAsync();
        var setup = _setup = new();
        byte[] key = [];
        try
        {
            if (_session != session) return HelloResult.Superseded;
            lock (_gate) key = session.CopyDataKey();
            Touch();
            await Task.Run(() => hello.Enable(key, SetupReason, setup.Token));
            _helloLost = false;
            await TryDropLegacyAsync(true); // 設定檔遺失過的話，舊金鑰可能還在
            return HelloResult.Unlocked;
        }
        catch (UserKeyException e) { return setup.IsCancellationRequested ? HelloResult.Superseded : Describe(e); }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            if (_setup == setup) _setup = null;
            _helloGate.Release();
        }
    }

    /// <summary>關閉 Hello 解鎖，也刪除 0.4.0 留下的舊金鑰。</summary>
    public async Task DisableHelloAsync()
    {
        _setup?.Cancel();
        await _helloGate.WaitAsync();
        try
        {
            await Task.Run(hello.Disable);
            _helloLost = false;
            await DropLegacyAsync();
        }
        finally { _helloGate.Release(); }
    }

    /// <summary>只刪除 0.4.0 留下的舊金鑰，不影響 Hello。</summary>
    public Task ForgetLegacyAsync() => DropLegacyAsync();

    /// <summary>先刪金鑰再改設定；刪不掉時設定還在，下次解鎖會再刪。</summary>
    /// <param name="always">設定沒有記錄也刪。</param>
    async Task DropLegacyAsync(bool always = false)
    {
        if (!Settings.RememberComputer && !always) return;
        try { await Task.Run(keys.Delete); }
        catch (KeyStoreException) when (!Settings.RememberComputer) { UpdateSettings(Settings with { RememberComputer = true }); throw; }
        if (Settings.RememberComputer) UpdateSettings(Settings with { RememberComputer = false });
    }

    async Task TryDropLegacyAsync(bool always = false)
    {
        try { await DropLegacyAsync(always); } catch (Exception e) when (e is KeyStoreException or IOException or UnauthorizedAccessException) { }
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
        await TryDropLegacyAsync();
        return Describe(await RewrapAsync(session) ? warning : string.Join(T("；"), new[] { warning, T("沒有完成驗證，已關閉 {0} 解鎖。可以在設定頁重新開啟", UserKeys.Name) }.OfType<string>()));

        static string? Describe(string? problem) => problem is null ? null : T("主密碼已變更，但{0}", problem);
    }

    /// <summary>資料金鑰已換，要重新包住。</summary>
    /// <returns>是否還能用 Hello 解鎖；沒開啟時也是 true。</returns>
    async Task<bool> RewrapAsync(VaultSession session)
    {
        await _helloGate.WaitAsync();
        byte[] key = [];
        var setup = _setup = new();
        try
        {
            if (!HelloEnabled) return true;
            if (_session != session) { _helloLost = true; return true; } // 已上鎖；下次改用主密碼並重新設定
            lock (_gate) key = session.CopyDataKey();
            await Task.Run(() => hello.Rewrap(key, SetupReason, setup.Token));
            _helloLost = false;
            return true;
        }
        catch (UserKeyException) when (setup.IsCancellationRequested) { _helloLost = true; return true; } // 途中上鎖，處理同上
        catch (Exception e) when (e is UserKeyException or IOException or UnauthorizedAccessException)
        {
            try { await Task.Run(hello.Disable); } catch (Exception d) when (d is IOException or UnauthorizedAccessException) { _helloLost = true; }
            return false;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            if (_setup == setup) _setup = null;
            _helloGate.Release();
        }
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
            CancelHello();
            CloseSession();
            _legacyLost = false; // 先前可能只是檔案損壞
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
    /// 給程式與 AI 的要求讀取；上鎖時回傳 null，不會自己取用任何金鑰。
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
            catch (ObjectDisposedException) { /* 剛好上鎖 */ }
        return null;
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
        CancelHello();
        LockRequested?.Invoke();
        if (_session is null) return;
        CloseSession();
        StateChanged?.Invoke();
    }

    void CancelHello()
    {
        Withdraw(_verifying);
        _setup?.Cancel();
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

    Task OpenAsync(Func<VaultSession> open) => OpenAsync(open, _lockRequests, CancellationToken.None);

    /// <param name="requests">開始解鎖時的上鎖要求次數。</param>
    /// <param name="cancel">開檔途中取消的話，開好也不解鎖。</param>
    async Task OpenAsync(Func<VaultSession> open, int requests, CancellationToken cancel)
    {
        if (_session is not null) throw new InvalidOperationException(T("已經解鎖"));
        // 開啟時可能會寫回檔案（還原後清授權），不能和還原交錯
        var session = await Task.Run(() => { lock (_gate) return open(); });
        // 推導金鑰的期間電腦可能已鎖定，以上鎖要求為準
        if (requests != _lockRequests || cancel.IsCancellationRequested || _session is not null) { session.Dispose(); return; }
        _session = session;
        WritePendingAudit(session);
        PurgeExpired(session);
        _idle = time.CreateTimer(_ => (post ?? (a => a()))(Lock), null, TimeSpan.FromMinutes(Settings.AutoLockMinutes), Timeout.InfiniteTimeSpan);
        StateChanged?.Invoke();
    }

    void CloseSession()
    {
        _idle?.Dispose();
        _idle = null;
        var session = _session;
        _session = null;
        if (session is not null) AutoPrompt = true;
        lock (_gate) session?.Dispose();
    }

    public void Dispose() { CancelHello(); CloseSession(); }
}
