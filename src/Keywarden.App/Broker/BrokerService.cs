using Keywarden.Core.Broker;
using Keywarden.Core.Vault;

namespace Keywarden.App.Broker;

public enum ApprovalAnswer { Deny, Once, Hour, TimedOut }

/// <param name="Source">呼叫端自報，未驗證。</param>
/// <param name="CanRemember">環境沒有設為每次都要核准，可以選「允許 1 小時」。</param>
public sealed record ApprovalRequest(string Source, UseRequest Use, bool CanRemember);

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

    sealed class Refused(BrokerError error, string message) : Exception(message) { public BrokerError Error => error; }

    /// <summary>尚未到期的「允許 1 小時」。只存在記憶體，程式結束即失效。</summary>
    public IReadOnlyList<Grant> Grants => [.. _grants.Values.Where(g => g.Until > time.GetUtcNow()).OrderBy(g => g.Until)];

    public void RevokeAllGrants() => _grants.Clear();

    /// <summary>紀錄或授權有變動。</summary>
    public event Action? Changed;

    /// <param name="cancel">呼叫端中斷；詢問中會關閉視窗，執行中會結束程式。</param>
    public async Task HandleAsync(ClientMessage message, Func<ServerMessage, Task> send, CancellationToken cancel)
    {
        ServerMessage reply;
        try
        {
            reply = message switch
            {
                ListCredentials list => await ListAsync(list),
                RunCommand run => new Exited(await RunAsync(run, send, cancel)),
                _ => new Failed(BrokerError.Invalid, "不支援的要求"),
            };
        }
        catch (Refused e) { reply = new Failed(e.Error, e.Message); }
        catch (CommandException e) { reply = new Failed(BrokerError.Invalid, e.Message); }
        await send(reply);
    }

    async Task<ServerMessage> ListAsync(ListCredentials list)
    {
        var data = await vault.ReadAsync() ?? throw new Refused(BrokerError.Locked, "keywarden 已上鎖，請先解鎖");
        if (list.Environment is { } wanted && !data.Environments.Any(e => Same(e.Name, wanted)))
            throw new Refused(BrokerError.NotFound, $"沒有「{wanted}」這個環境，可用的有：{string.Join("、", data.Environments.Select(e => e.Name))}");
        return new CredentialList([.. data.Entries.Where(e => list.Environment is null || Same(e.Environment, list.Environment))
            .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.Environment, StringComparer.OrdinalIgnoreCase)
            .Select(e => new CredentialInfo(e.Id, e.Name, e.Environment, e.Host, e.Description))]);
    }

    async Task<int> RunAsync(RunCommand command, Func<ServerMessage, Task> send, CancellationToken cancel)
    {
        var source = command.Source.Length > 100 ? command.Source[..100] : command.Source;
        var data = await ReadOrUnlockAsync(source, cancel);
        var entry = Find(data, command.Credential);
        // 解析路徑可能碰到很慢的網路磁碟，不能卡住畫面
        var executable = await Task.Run(() => CommandRunner.Resolve(command.Executable, command.WorkingDirectory, command.CallerEnvironment), cancel);
        var request = UseRequest.For(entry, executable, command.Arguments, Path.GetFullPath(command.WorkingDirectory), command.Variables);
        CommandRunner.Check(request);

        var outcome = IsGranted(data, request) ? UseOutcome.UsedAuthorization : await AskAsync(source, data, request, cancel);
        cancel.ThrowIfCancellationRequested();
        var record = new AuditRecord(time.GetUtcNow(), source, request, outcome, null);
        var recorded = await TryAuditAsync(s => s.AppendAudit(record));
        if (outcome == UseOutcome.Denied) throw new Refused(BrokerError.Denied, "使用者拒絕了這個要求");
        if (outcome == UseOutcome.TimedOut) throw new Refused(BrokerError.TimedOut, "沒有人回應核准，已視為拒絕");
        if (!recorded) throw new Refused(BrokerError.Invalid, "無法寫入使用紀錄，沒有執行");

        try
        {
            var code = await Task.Run(() => CommandRunner.RunAsync(request, entry.Password, command.CallerEnvironment, (error, bytes) => send(new Output(error, bytes)), cancel), cancel);
            await TryAuditAsync(s => s.UpdateAudit(record, record with { ExitCode = code }));
            return code;
        }
        catch (CommandException)
        {
            await TryAuditAsync(s => s.UpdateAudit(record, record with { Outcome = UseOutcome.Failed }));
            throw;
        }
    }

    async Task<VaultData> ReadOrUnlockAsync(string source, CancellationToken cancel)
    {
        if (await vault.ReadAsync() is { } data) return data;
        if (vault.State == VaultState.Locked && await approver.RequestUnlockAsync(source, cancel) && await vault.ReadAsync() is { } unlocked) return unlocked;
        throw new Refused(BrokerError.Locked, "keywarden 已上鎖，沒有執行");
    }

    static CredentialEntry Find(VaultData data, string wanted)
    {
        var found = data.Entries.Where(e => e.Id == wanted).ToList();
        if (found.Count == 0) found = [.. data.Entries.Where(e => Same($"{e.Name}/{e.Environment}", wanted))];
        return found.Count switch
        {
            1 => found[0],
            0 => throw new Refused(BrokerError.NotFound, $"找不到「{wanted}」，請用「名稱/環境」或識別碼指定，可用 kw list 查看"),
            _ => throw new Refused(BrokerError.NotFound, $"「{wanted}」不只一筆，請改用識別碼：\n" + string.Join("\n", found.Select(e => $"  {e.Id}  {e.Host}  {e.Description.ReplaceLineEndings(" ")}"))),
        };
    }

    async Task<UseOutcome> AskAsync(string source, VaultData data, UseRequest request, CancellationToken cancel)
    {
        await _asking.WaitAsync(cancel);
        try
        {
            // 排隊的期間可能剛允許過相同要求，或環境改成每次都要核准
            data = await vault.ReadAsync() ?? data;
            if (IsGranted(data, request)) return UseOutcome.UsedAuthorization;
            var canRemember = CanRemember(data, request);
            var answer = await approver.AskAsync(new(source, request, canRemember), cancel);
            if (answer == ApprovalAnswer.Hour && canRemember)
            {
                _grants[request.Key] = new(request, time.GetUtcNow() + GrantTime);
                return UseOutcome.AllowedForHour;
            }
            return answer switch
            {
                ApprovalAnswer.Once or ApprovalAnswer.Hour => UseOutcome.Allowed,
                ApprovalAnswer.TimedOut => UseOutcome.TimedOut,
                _ => UseOutcome.Denied,
            };
        }
        finally { _asking.Release(); }
    }

    bool IsGranted(VaultData data, UseRequest request) => data.IsAuthorized(request)
        || (CanRemember(data, request) && _grants.TryGetValue(request.Key, out var grant) && grant.Until > time.GetUtcNow());

    static bool CanRemember(VaultData data, UseRequest request) => data.Environments.Any(e => e.Name == request.Environment && !e.AlwaysAsk);

    async Task<bool> TryAuditAsync(Action<VaultSession> write)
    {
        try { await vault.AuditAsync(write); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        Changed?.Invoke();
        return true;
    }

    static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
}
