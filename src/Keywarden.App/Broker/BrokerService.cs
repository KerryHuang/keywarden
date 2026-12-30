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
    /// <summary>請使用者解鎖主視窗；沒有解鎖時回傳 false。</summary>
    Task<bool> RequestUnlockAsync(string source, CancellationToken cancel);
}

public sealed record Grant(UseRequest Request, DateTimeOffset Until);

/// <summary>
/// 處理 kw 送來的要求：找帳密、比對授權、詢問使用者、啟動程式、留下紀錄。
/// 任何一步不成立都不啟動程式；回應中不會有帳號與密碼。
/// </summary>
public sealed class BrokerService(VaultController vault, IApprover approver, TimeProvider time)
{
    static readonly TimeSpan GrantTime = TimeSpan.FromHours(1);
    readonly Dictionary<string, Grant> _grants = [];
    readonly SemaphoreSlim _asking = new(1);
    int _active;
    bool _paused;

    sealed class Refused(BrokerError error, string message) : Exception(message) { public BrokerError Error => error; }

    /// <summary>尚未到期的「允許 1 小時」。只存在記憶體，程式結束即失效。</summary>
    public IReadOnlyList<Grant> Grants => [.. _grants.Values.Where(g => g.Until > time.GetUtcNow()).OrderBy(g => g.Until)];

    public void RevokeAllGrants() => _grants.Clear();
    public void RevokeGrant(Grant grant) => _grants.Remove(grant.Request.Key);

    /// <summary>帳密刪除時撤銷它的限時允許。識別碼在復原後不變，留著就會重新生效。</summary>
    public void RevokeGrants(string entryId)
    {
        foreach (var key in _grants.Where(g => g.Value.Request.EntryId == entryId).Select(g => g.Key).ToList()) _grants.Remove(key);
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
                    ListCredentials list => await ListAsync(list),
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

    async Task<ServerMessage> ListAsync(ListCredentials list)
    {
        var data = await vault.ReadAsync() ?? throw new Refused(BrokerError.Locked, T("keywarden 已上鎖，請先解鎖"));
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
        var source = command.Source.Length > 100 ? command.Source[..100] : command.Source;
        await ReadOrUnlockAsync(source, cancel);
        // 解析路徑可能碰到很慢的網路磁碟，不能卡住畫面；做完才讀取要用來判斷的資料
        var executable = await Task.Run(() => CommandRunner.Resolve(command.Executable, command.WorkingDirectory, command.CallerEnvironment), cancel);
        var (outcome, request, password) = await DecideAsync(source, command, executable, cancel);
        cancel.ThrowIfCancellationRequested();

        var record = new AuditRecord(time.GetUtcNow(), source, request, outcome, null);
        var recorded = await TryAuditAsync(s => s.AppendAudit(record));
        if (outcome == UseOutcome.Denied) throw new Refused(BrokerError.Denied, T("使用者拒絕了這個要求"));
        if (outcome == UseOutcome.TimedOut) throw new Refused(BrokerError.TimedOut, T("沒有人回應核准，已視為拒絕"));
        if (!recorded) throw new Refused(BrokerError.Invalid, T("無法寫入使用紀錄，沒有執行"));

        try
        {
            var code = await Task.Run(() => CommandRunner.RunAsync(request, password, command.CallerEnvironment, (error, bytes) => send(new Output(error, bytes)), cancel), cancel);
            await TryAuditAsync(s => s.UpdateAudit(record, record with { ExitCode = code }));
            return code;
        }
        catch (CommandException)
        {
            await TryAuditAsync(s => s.UpdateAudit(record, record with { Outcome = UseOutcome.Failed }));
            throw;
        }
    }

    async Task<Decision> DecideAsync(string source, RunCommand command, string executable, CancellationToken cancel)
    {
        while (true)
        {
            var (data, request, password) = await LoadAsync();
            if (IsGranted(data, request)) return new(UseOutcome.UsedAuthorization, request, password);
            await _asking.WaitAsync(cancel);
            try
            {
                // 排隊期間可能已上鎖、剛允許過相同要求，或帳密與環境設定改變，所以重讀
                (data, request, password) = await LoadAsync();
                if (IsGranted(data, request)) return new(UseOutcome.UsedAuthorization, request, password);
                if (await AskUntilLockedAsync(new(source, request, data.CanAuthorize(request), data.EnvironmentNames), cancel) is not { } answer) continue;
                if (answer == ApprovalAnswer.Deny) return new(UseOutcome.Denied, request, "");
                if (answer == ApprovalAnswer.TimedOut) return new(UseOutcome.TimedOut, request, "");

                var (after, now, latest) = await LoadAsync();
                if (now.Key != request.Key) throw new Refused(BrokerError.Invalid, T("帳密在詢問期間已變更，沒有執行"));
                if (answer != ApprovalAnswer.Hour || !after.CanAuthorize(request)) return new(UseOutcome.Allowed, request, latest);
                _grants[request.Key] = new(request, time.GetUtcNow() + GrantTime);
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
        vault.LockRequested += OnLock;
        try
        {
            var answer = await approver.AskAsync(request, locked.Token);
            return locked.IsCancellationRequested && !cancel.IsCancellationRequested ? null : answer;
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { return null; }
        finally { vault.LockRequested -= OnLock; }
    }

    async Task<VaultData> ReadOrUnlockAsync(string source, CancellationToken cancel)
    {
        if (await vault.ReadAsync() is { } data) return data;
        if (vault.State == VaultState.Locked && await approver.RequestUnlockAsync(source, cancel) && await vault.ReadAsync() is { } unlocked) return unlocked;
        throw new Refused(BrokerError.Locked, T("keywarden 已上鎖，沒有執行"));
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
        || (data.CanAuthorize(request) && _grants.TryGetValue(request.Key, out var grant) && grant.Until > time.GetUtcNow());

    /// <returns>是否已經寫入。</returns>
    async Task<bool> TryAuditAsync(Action<VaultSession> write)
    {
        bool written;
        try { written = await vault.AuditAsync(write); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        Changed?.Invoke();
        return written;
    }

    static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
}
