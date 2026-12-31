using Keywarden.Core.Broker;
using Keywarden.Core.Vault;

namespace Keywarden.App.Broker;

public enum ApprovalAnswer { Deny, Once, Hour, TimedOut }

/// <param name="Source">呼叫端自報，未驗證。</param>
/// <param name="Environments">目前所有環境的名稱，決定環境怎麼顯示。</param>
/// <param name="CanRemember">環境沒有設為每次都要核准，可以選「允許 1 小時」。</param>
public sealed record ApprovalRequest(string Source, UseRequest Use, bool CanRemember, IReadOnlyList<string> Environments);

public interface IApprover
{
    Task<ApprovalAnswer> AskAsync(ApprovalRequest request, CancellationToken cancel);
    /// <summary>請使用者解鎖；沒有解鎖時回傳 false。</summary>
    /// <param name="source">要使用帳密的程式；null 表示只要列出名稱。</param>
    Task<bool> RequestUnlockAsync(string? source, CancellationToken cancel);
}

public sealed record Grant(UseRequest Request, DateTimeOffset Until);

/// <summary>
/// 處理 kw 送來的要求：找帳密、比對授權、詢問使用者、啟動程式、留下紀錄。
/// 任何一步不成立都不啟動程式；回應中不會有帳號與密碼。
/// </summary>
public sealed class BrokerService
{
    static readonly TimeSpan GrantTime = TimeSpan.FromHours(1);
    readonly Dictionary<string, Grant> _grants = [];
    readonly List<Pending> _pending = []; // 程式裡都在 UI 執行緒，但測試會同時從多個執行緒進來，存取時要鎖住
    readonly SemaphoreSlim _asking = new(1);
    readonly VaultController _vault;
    readonly IApprover _approver;
    readonly TimeProvider _time;
    int _active;
    bool _paused;

    sealed class Refused(BrokerError error, string message) : Exception(message) { public BrokerError Error => error; }

    public BrokerService(VaultController vault, IApprover approver, TimeProvider time)
    {
        (_vault, _approver, _time) = (vault, approver, time);
        vault.Saved += OnSaved;
        vault.Restored += OnRestored;
    }

    /// <summary>尚未到期的「允許 1 小時」。只存在記憶體，程式結束即失效。</summary>
    public IReadOnlyList<Grant> Grants => [.. _grants.Values.Where(g => g.Until > _time.GetUtcNow()).OrderBy(g => g.Until)];

    public void RevokeAllGrants() => _grants.Clear();
    public void RevokeGrant(Grant grant) => _grants.Remove(grant.Request.Key);

    /// <summary>處理中的要求，記下途中被刪除的帳密。復原後識別碼與內容都不變，只比對內容會讓舊核准繼續有效。</summary>
    sealed class Pending
    {
        public HashSet<string> Deleted { get; } = [];
        public bool Restored { get; set; }
        public void Reset() { Deleted.Clear(); Restored = false; }
        public void Check(UseRequest request) { if (Restored || Deleted.Contains(request.EntryId)) throw new Refused(BrokerError.Invalid, T("帳密在詢問期間已變更，沒有執行")); }
    }

    void OnSaved()
    {
        if (_vault.Data is not { } data) return;
        var deleted = data.Deleted.Select(d => d.Entry.Id).ToHashSet();
        foreach (var key in _grants.Where(g => deleted.Contains(g.Value.Request.EntryId)).Select(g => g.Key).ToList()) _grants.Remove(key);
        lock (_pending) foreach (var p in _pending) p.Deleted.UnionWith(deleted);
    }

    /// <summary>還原備份後，先前的核准與限時允許都不算數。</summary>
    void OnRestored()
    {
        _grants.Clear();
        lock (_pending) foreach (var p in _pending) p.Restored = true;
    }

    /// <summary>更新前停止接受要求；還有要求在等待核准或執行中時不暫停並回傳 false。</summary>
    public bool TryPause()
    {
        if (_active > 0) return false;
        return _paused = true;
    }

    public void Resume() => _paused = false;

    /// <summary>紀錄或授權有變動。</summary>
    public event Action? Changed;

    /// <param name="cancel">呼叫端中斷；詢問中會關閉視窗，執行中會結束程式。</param>
    public async Task HandleAsync(ClientMessage message, Func<ServerMessage, Task> send, CancellationToken cancel)
    {
        if (_paused) { await send(new Failed(BrokerError.NotRunning, T("keywarden 正在更新，請稍後再試"))); return; }
        _active++;
        try
        {
            ServerMessage reply;
            try
            {
                reply = message switch
                {
                    ListCredentials list => await ListAsync(list, cancel),
                    RunCommand run => new Exited(await RunAsync(run, send, cancel)),
                    _ => new Failed(BrokerError.Invalid, T("不支援的要求")),
                };
            }
            catch (Refused e) { reply = new Failed(e.Error, e.Message); }
            catch (CommandException e) { reply = new Failed(BrokerError.Invalid, e.Message); }
            await send(reply);
        }
        finally { _active--; }
    }

    async Task<ServerMessage> ListAsync(ListCredentials list, CancellationToken cancel)
    {
        // 沒有開 Hello 時立即回報，不為了列清單要使用者輸入主密碼
        var data = (_vault.HelloEnabled ? await TryReadOrUnlockAsync(null, cancel) : await _vault.ReadAsync()) ?? throw new Refused(BrokerError.Locked, T("keywarden 已上鎖，請先解鎖"));
        if (list.Environment is { } wanted && !data.Environments.Any(e => Same(e.Name, wanted)))
            throw new Refused(BrokerError.NotFound, T("沒有「{0}」這個環境，可用的有：{1}", wanted, string.Join(T("、"), data.EnvironmentNames)));
        return new CredentialList([.. data.Entries.Where(e => list.Environment is null || Same(e.Environment, list.Environment))
            .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.Environment, StringComparer.OrdinalIgnoreCase)
            .Select(e => new CredentialInfo(e.Id, e.Name, e.Environment, e.Host, e.Description) { Category = e.Category })]);
    }

    /// <summary>已允許的要求。密碼取自決定當下的保管檔。</summary>
    sealed record Decision(UseOutcome Outcome, UseRequest Request, string Password)
    {
        public override string ToString() => $"Decision {Outcome}";
    }

    async Task<int> RunAsync(RunCommand command, Func<ServerMessage, Task> send, CancellationToken cancel)
    {
        var pending = new Pending();
        lock (_pending) _pending.Add(pending);
        try { return await RunAsync(command, pending, send, cancel); }
        finally { lock (_pending) _pending.Remove(pending); }
    }

    async Task<int> RunAsync(RunCommand command, Pending pending, Func<ServerMessage, Task> send, CancellationToken cancel)
    {
        var source = command.Source.Length > 100 ? command.Source[..100] : command.Source;
        await ReadOrUnlockAsync(source, cancel);
        // 解析路徑可能碰到很慢的網路磁碟，不能卡住畫面；做完才讀取要用來判斷的資料
        var executable = await Task.Run(() => CommandRunner.Resolve(command.Executable, command.WorkingDirectory, command.CallerEnvironment), cancel);
        var (outcome, request, password) = await DecideAsync(source, command, executable, pending, cancel);
        cancel.ThrowIfCancellationRequested();

        var record = new AuditRecord(_time.GetUtcNow(), source, request, outcome, null);
        var recorded = await TryAuditAsync(s => s.AppendAudit(record));
        if (outcome == UseOutcome.Denied) throw new Refused(BrokerError.Denied, T("使用者拒絕了這個要求"));
        if (outcome == UseOutcome.TimedOut) throw new Refused(BrokerError.TimedOut, T("沒有人回應核准，已視為拒絕"));
        if (!recorded) throw new Refused(BrokerError.Invalid, T("無法寫入使用紀錄，沒有執行"));

        try
        {
            pending.Check(request); // 寫紀錄的期間也可能刪除。通過之後就視為已啟動，刪除收不回來
            var code = await Task.Run(() => CommandRunner.RunAsync(request, password, command.CallerEnvironment, (error, bytes) => send(new Output(error, bytes)), cancel), cancel);
            await TryAuditAsync(s => s.UpdateAudit(record, record with { ExitCode = code }));
            return code;
        }
        catch (Exception e) when (e is CommandException or Refused)
        {
            await TryAuditAsync(s => s.UpdateAudit(record, record with { Outcome = UseOutcome.Failed }));
            throw;
        }
    }

    async Task<Decision> DecideAsync(string source, RunCommand command, string executable, Pending pending, CancellationToken cancel)
    {
        while (true)
        {
            pending.Reset();
            var (data, request, password) = await LoadAsync();
            if (IsGranted(data, request)) return new(UseOutcome.UsedAuthorization, request, password);
            await _asking.WaitAsync(cancel);
            try
            {
                // 排隊期間可能已上鎖、剛允許過相同要求，或帳密與環境設定改變，所以重讀
                pending.Reset();
                (data, request, password) = await LoadAsync();
                if (IsGranted(data, request)) return new(UseOutcome.UsedAuthorization, request, password);
                if (await AskUntilLockedAsync(new(source, request, data.CanAuthorize(request), data.EnvironmentNames), cancel) is not { } answer) continue;
                if (answer == ApprovalAnswer.Deny) return new(UseOutcome.Denied, request, "");
                if (answer == ApprovalAnswer.TimedOut) return new(UseOutcome.TimedOut, request, "");

                var (after, now, latest) = await LoadAsync();
                pending.Check(request);
                if (now.Key != request.Key) throw new Refused(BrokerError.Invalid, T("帳密在詢問期間已變更，沒有執行"));
                if (answer != ApprovalAnswer.Hour || !after.CanAuthorize(request)) return new(UseOutcome.Allowed, request, latest);
                _grants[request.Key] = new(request, _time.GetUtcNow() + GrantTime);
                return new(UseOutcome.AllowedForHour, request, latest);
            }
            finally { _asking.Release(); }
        }

        async Task<(VaultData, UseRequest, string)> LoadAsync()
        {
            var data = await ReadOrUnlockAsync(source, cancel);
            var entry = Find(data, command.Credential);
            var request = UseRequest.For(entry, executable, command.Arguments, Path.GetFullPath(command.WorkingDirectory), command.Variables);
            CommandRunner.Check(request);
            return (data, request, entry.Password);
        }
    }

    /// <summary>詢問途中上鎖就關閉核准視窗並回傳 null，由呼叫的人重新取得資料再問。</summary>
    async Task<ApprovalAnswer?> AskUntilLockedAsync(ApprovalRequest request, CancellationToken cancel)
    {
        using var locked = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        void OnLock() => locked.Cancel();
        _vault.LockRequested += OnLock;
        try
        {
            var answer = await _approver.AskAsync(request, locked.Token);
            return locked.IsCancellationRequested && !cancel.IsCancellationRequested ? null : answer;
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { return null; }
        finally { _vault.LockRequested -= OnLock; }
    }

    async Task<VaultData> ReadOrUnlockAsync(string source, CancellationToken cancel) =>
        await TryReadOrUnlockAsync(source, cancel) ?? throw new Refused(BrokerError.Locked, T("keywarden 已上鎖，沒有執行"));

    async Task<VaultData?> TryReadOrUnlockAsync(string? source, CancellationToken cancel)
    {
        if (await _vault.ReadAsync() is { } data) return data;
        return _vault.State == VaultState.Locked && await _approver.RequestUnlockAsync(source, cancel) ? await _vault.ReadAsync() : null;
    }

    static CredentialEntry Find(VaultData data, string wanted)
    {
        var found = data.Entries.Where(e => e.Id == wanted).ToList();
        if (found.Count == 0) found = [.. data.Entries.Where(e => Same($"{e.Name}/{e.Environment}", wanted))];
        return found.Count switch
        {
            1 => found[0],
            0 => throw new Refused(BrokerError.NotFound, T("找不到「{0}」，請用「名稱/環境」或識別碼指定，可用 kw list 查看", wanted)),
            _ => throw new Refused(BrokerError.NotFound, T("「{0}」不只一筆，請改用識別碼：", wanted) + "\n" + string.Join("\n", found.Select(e => $"  {e.Id}  {e.Host}  {e.Description.ReplaceLineEndings(" ")}"))),
        };
    }

    bool IsGranted(VaultData data, UseRequest request) => data.IsAuthorized(request)
        || (data.CanAuthorize(request) && _grants.TryGetValue(request.Key, out var grant) && grant.Until > _time.GetUtcNow());

    /// <returns>是否已經寫入。</returns>
    async Task<bool> TryAuditAsync(Action<VaultSession> write)
    {
        bool written;
        try { written = await _vault.AuditAsync(write); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        Changed?.Invoke();
        return written;
    }

    static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
}
