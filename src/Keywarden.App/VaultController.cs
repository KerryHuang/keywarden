using System.Security.Cryptography;
using Keywarden.Core;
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
    // 背景推導金鑰時不能同時釋放 session
    readonly Lock _gate = new();
    VaultSession? _session;
    ITimer? _idle;
    int _lockRequests;

    public event Action? StateChanged;

    public VaultState State => _session is not null ? VaultState.Unlocked : store.Exists ? VaultState.Locked : VaultState.Missing;

    /// <summary>上鎖時為 null。</summary>
    public VaultData? Data => _session?.Data;

    public Settings Settings => settings.Current;

    public void UpdateSettings(Settings value)
    {
        settings.Save(value);
        Touch();
    }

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
            try { StoreKey(_session); } catch (KeyStoreException) { }
    }

    /// <summary>沒開啟記住、讀不到金鑰或金鑰不符時回傳 false，改請使用者輸入主密碼。</summary>
    public async Task<bool> TryUnlockRememberedAsync()
    {
        if (!Settings.RememberComputer) return false;
        byte[]? key;
        try { key = keys.Load(); } catch (KeyStoreException) { return false; }
        if (key is null) return false;
        try
        {
            await OpenAsync(() => store.UnlockWithKey(key));
            return _session is not null;
        }
        catch (SealedFileException)
        {
            try { keys.Delete(); } catch (KeyStoreException) { }
            return false;
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    public Task SetRememberAsync(bool remember)
    {
        if (remember) StoreKey(Session); else keys.Delete();
        UpdateSettings(Settings with { RememberComputer = remember });
        return Task.CompletedTask;
    }

    /// <returns>需要告訴使用者的提示；null 表示全部完成。</returns>
    public async Task<string?> ChangePasswordAsync(string current, string next)
    {
        var session = Session;
        Touch();
        await Task.Run(() =>
        {
            lock (_gate)
            {
                if (!session.VerifyPassword(current)) throw new VaultRuleException("目前的主密碼不對");
                session.ChangePassword(next);
            }
        });
        if (!Settings.RememberComputer || _session != session) return null;
        try { StoreKey(session); return null; }
        catch (KeyStoreException)
        {
            try { keys.Delete(); } catch (KeyStoreException) { }
            UpdateSettings(Settings with { RememberComputer = false });
            return "主密碼已變更，但無法更新系統金鑰中心，已關閉「記住這台電腦」";
        }
    }

    public Task<bool> VerifyPasswordAsync(string password)
    {
        var session = Session;
        Touch();
        return Task.Run(() => { lock (_gate) return session.VerifyPassword(password); });
    }

    public IReadOnlyList<BackupInfo> ListBackups() => store.ListBackups();

    /// <summary>還原後一律上鎖，請使用者重新解鎖。</summary>
    public void RestoreBackup(BackupInfo backup)
    {
        store.RestoreBackup(backup);
        CloseSession();
        StateChanged?.Invoke();
    }

    public void Save(VaultData data)
    {
        Touch();
        Session.Save(data);
    }

    public void Lock()
    {
        _lockRequests++;
        if (_session is null) return;
        CloseSession();
        StateChanged?.Invoke();
    }

    /// <summary>使用者有操作，重新計算閒置時間。</summary>
    public void Touch() => _idle?.Change(TimeSpan.FromMinutes(Settings.AutoLockMinutes), Timeout.InfiniteTimeSpan);

    VaultSession Session => _session ?? throw new InvalidOperationException("已上鎖");

    async Task OpenAsync(Func<VaultSession> open)
    {
        if (_session is not null) throw new InvalidOperationException("已經解鎖");
        var requests = _lockRequests;
        var session = await Task.Run(open);
        // 推導金鑰的期間電腦可能已鎖定，以上鎖要求為準
        if (requests != _lockRequests || _session is not null) { session.Dispose(); return; }
        _session = session;
        _idle = time.CreateTimer(_ => (post ?? (a => a()))(Lock), null, TimeSpan.FromMinutes(Settings.AutoLockMinutes), Timeout.InfiniteTimeSpan);
        StateChanged?.Invoke();
    }

    void StoreKey(VaultSession session)
    {
        var key = session.CopyDataKey();
        try { keys.Save(key); }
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
