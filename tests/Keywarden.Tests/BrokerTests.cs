using System.IO.Pipes;
using System.Text;
using Avalonia.Headless.XUnit;
using Keywarden.App;
using Keywarden.App.Broker;
using Keywarden.Core.Broker;
using Keywarden.Core.Vault;

namespace Keywarden.Tests;

sealed class FakeApprover : IApprover
{
    public ApprovalAnswer Answer = ApprovalAnswer.Deny;
    public Func<ApprovalRequest, CancellationToken, Task<ApprovalAnswer>>? OnAsk;
    public Func<Task<bool>>? OnUnlock;
    public readonly List<ApprovalRequest> Asked = [];
    public int UnlockRequests;
    public Task<ApprovalAnswer> AskAsync(ApprovalRequest request, CancellationToken cancel) { Asked.Add(request); return OnAsk?.Invoke(request, cancel) ?? Task.FromResult(Answer); }
    public Task<bool> RequestUnlockAsync(string source, CancellationToken cancel) { UnlockRequests++; return OnUnlock?.Invoke() ?? Task.FromResult(false); }
}

public sealed class BrokerTests : IDisposable
{
    readonly VaultFixture _f = new();
    readonly FakeApprover _approver = new();
    readonly BrokerService _broker;
    readonly List<ServerMessage> _sent = [];
    static CancellationToken Ct => TestContext.Current.CancellationToken;
    VaultController V => _f.Vault;

    public BrokerTests() => _broker = new(V, _approver, _f.Time);
    public void Dispose() => _f.Dispose();

    async Task Unlocked(params CredentialEntry[] entries)
    {
        _f.CreateFile(entries.Length > 0 ? entries : [_f.Entry("DB", account: "zzaccount"), _f.Entry("DB", "PRD", account: "zzaccount")]);
        await V.UnlockAsync(VaultFixture.Password);
    }

    RunCommand Command(string credential = "DB/Staging", string[]? args = null, string? cwd = null, string variable = "KW_PASSWORD") =>
        new(credential, CommandRunnerTests.Tool, args ?? ["touch", _f.Dir["ran"]], cwd ?? _f.Dir.Root, new() { [variable] = "password" }, CommandRunnerTests.Env, "測試");

    async Task<ServerMessage> Send(ClientMessage message, CancellationToken? cancel = null)
    {
        await _broker.HandleAsync(message, m => { lock (_sent) _sent.Add(m); return Task.CompletedTask; }, cancel ?? Ct);
        return _sent[^1];
    }

    bool Ran() { var ran = File.Exists(_f.Dir["ran"]); File.Delete(_f.Dir["ran"]); return ran; }
    static BrokerError Error(ServerMessage m) => Assert.IsType<Failed>(m).Error;

    async Task<IReadOnlyList<AuditRecord>> Audit()
    {
        if (V.State == VaultState.Locked) await V.UnlockAsync(VaultFixture.Password);
        return V.ReadAudit();
    }

    [Theory, InlineData(ApprovalAnswer.Deny, BrokerError.Denied, UseOutcome.Denied), InlineData(ApprovalAnswer.TimedOut, BrokerError.TimedOut, UseOutcome.TimedOut)]
    public async Task 拒絕與逾時都不啟動並留下紀錄(ApprovalAnswer answer, BrokerError error, UseOutcome outcome)
    {
        await Unlocked();
        _approver.Answer = answer;
        Assert.Equal(error, Error(await Send(Command())));
        Assert.False(Ran());
        var r = Assert.Single(await Audit());
        Assert.Equal((outcome, null, "測試", "zzaccount"), (r.Outcome, r.ExitCode, r.Source, r.Request.Account));
    }

    [Fact]
    public async Task 上鎖且沒有解鎖時不啟動()
    {
        await Unlocked();
        V.Lock();
        _approver.Answer = ApprovalAnswer.Once;
        Assert.Equal(BrokerError.Locked, Error(await Send(Command())));
        Assert.Equal((1, 0, false), (_approver.UnlockRequests, _approver.Asked.Count, Ran()));
    }

    [Fact]
    public async Task 上鎖時請使用者解鎖後繼續核准()
    {
        await Unlocked();
        V.Lock();
        _approver.Answer = ApprovalAnswer.Once;
        _approver.OnUnlock = async () => { await V.UnlockAsync(VaultFixture.Password); return true; };
        Assert.Equal(new Exited(0), await Send(Command()));
        Assert.True(Ran());
    }

    [Fact]
    public async Task 允許一次後再次要求仍詢問()
    {
        await Unlocked();
        _approver.Answer = ApprovalAnswer.Once;
        Assert.Equal(new Exited(0), await Send(Command()));
        Assert.True(Ran());
        await Send(Command());
        Assert.Equal(2, _approver.Asked.Count);
        Assert.All(await Audit(), r => Assert.Equal((UseOutcome.Allowed, 0), (r.Outcome, r.ExitCode)));
    }

    [Fact]
    public async Task 允許一小時內相同要求不詢問()
    {
        await Unlocked();
        _approver.Answer = ApprovalAnswer.Hour;
        await Send(Command());
        Assert.Single(_broker.Grants);
        _approver.Answer = ApprovalAnswer.Deny;
        _f.Time.Advance(TimeSpan.FromMinutes(59));
        await V.UnlockAsync(VaultFixture.Password); // 閒置已自動上鎖；上鎖不影響期限
        Assert.Equal(new Exited(0), await Send(Command()));
        Assert.Single(_approver.Asked);
        _f.Time.Advance(TimeSpan.FromMinutes(2));
        Assert.Empty(_broker.Grants);
        await Send(Command());
        Assert.Equal(2, _approver.Asked.Count);
        Assert.Equal([UseOutcome.AllowedForHour, UseOutcome.UsedAuthorization, UseOutcome.Denied], (await Audit()).Select(r => r.Outcome));
    }

    [Fact]
    public async Task 參數目錄變數不同時重新詢問()
    {
        await Unlocked();
        _approver.Answer = ApprovalAnswer.Hour;
        await Send(Command());
        Directory.CreateDirectory(_f.Dir["other"]);
        await Send(Command(args: ["touch", _f.Dir["ran2"]]));
        await Send(Command(cwd: _f.Dir["other"]));
        await Send(Command(variable: "OTHER"));
        Assert.Equal(4, _approver.Asked.Count);
        _broker.RevokeAllGrants();
        await Send(Command());
        Assert.Equal(5, _approver.Asked.Count);
    }

    [Fact]
    public async Task 每次都要核准的環境不提供一小時()
    {
        await Unlocked();
        _approver.Answer = ApprovalAnswer.Hour;
        await Send(Command("DB/PRD"));
        await Send(Command("DB/PRD"));
        Assert.Equal(2, _approver.Asked.Count);
        Assert.All(_approver.Asked, a => Assert.False(a.CanRemember));
        await Send(Command());
        Assert.True(_approver.Asked[^1].CanRemember);
        V.Save(V.Data!.UpsertEnvironment("Staging", new("Staging", "#000000", true)));
        await Send(Command());
        Assert.Equal(4, _approver.Asked.Count);
    }

    [Fact]
    public async Task 事先授權在上鎖時仍可執行且主畫面維持上鎖()
    {
        await Unlocked();
        await V.SetRememberAsync(true);
        _approver.Answer = ApprovalAnswer.Once;
        await Send(Command());
        V.Save(V.Data!.Authorize((await Audit())[0].Request, _f.Time.GetUtcNow()));
        V.Lock();
        Ran();
        _approver.Answer = ApprovalAnswer.Deny;
        Assert.Equal(new Exited(0), await Send(Command()));
        Assert.True(Ran());
        Assert.Equal((VaultState.Locked, 1, 0), (V.State, _approver.Asked.Count, _approver.UnlockRequests));
        Assert.Equal(UseOutcome.UsedAuthorization, (await Audit())[^1].Outcome);
        V.Save(V.Data!.Revoke(V.Data!.Authorizations[0].Id));
        V.Lock();
        Assert.Equal(BrokerError.Denied, Error(await Send(Command())));
        Assert.Equal(2, _approver.Asked.Count);
        Assert.False(Ran());
    }

    [Fact]
    public async Task 執行途中上鎖仍遮蔽輸出且結束碼之後補記()
    {
        await Unlocked();
        _approver.Answer = ApprovalAnswer.Once;
        await _broker.HandleAsync(Command(args: ["secret"]), m => { lock (_sent) _sent.Add(m); if (m is Output && V.State == VaultState.Unlocked) V.Lock(); return Task.CompletedTask; }, Ct);
        Assert.Equal(VaultState.Locked, V.State);
        Assert.Equal(new Exited(0), _sent[^1]);
        Assert.Equal("a [REDACTED] b", Encoding.UTF8.GetString([.. _sent.OfType<Output>().Where(o => !o.Error).SelectMany(o => o.Data)]));
        var r = Assert.Single(await Audit());
        Assert.Equal((UseOutcome.Allowed, 0), (r.Outcome, r.ExitCode));
    }

    [Fact]
    public async Task 詢問與排隊途中上鎖時要重新解鎖()
    {
        await Unlocked();
        _approver.OnAsk = async (_, cancel) => { await Task.Delay(-1, cancel); return ApprovalAnswer.Once; };
        List<ServerMessage> a = [], b = [];
        var first = _broker.HandleAsync(Command(), m => { a.Add(m); return Task.CompletedTask; }, Ct);
        var second = _broker.HandleAsync(Command(args: ["touch", _f.Dir["ran2"]]), m => { b.Add(m); return Task.CompletedTask; }, Ct);
        for (var i = 0; i < 300 && _approver.Asked.Count == 0; i++) await Task.Delay(10, Ct);
        V.Lock();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Equal((BrokerError.Locked, BrokerError.Locked), (Error(a[^1]), Error(b[^1])));
        Assert.Equal((1, 2, false), (_approver.Asked.Count, _approver.UnlockRequests, Ran()));
    }

    [Fact]
    public async Task 詢問途中帳密改變就不執行()
    {
        await Unlocked();
        _approver.OnAsk = (r, _) => { V.Save(V.Data!.Upsert(V.Data.Entries.Single(e => e.Id == r.Use.EntryId) with { Host = "changed" })); return Task.FromResult(ApprovalAnswer.Hour); };
        Assert.Equal(BrokerError.Invalid, Error(await Send(Command())));
        Assert.False(Ran());
        Assert.Empty(_broker.Grants);
    }

    [Fact]
    public async Task 開始執行的紀錄寫不進去時不執行()
    {
        await Unlocked();
        await V.SetRememberAsync(true);
        _approver.Answer = ApprovalAnswer.Once;
        await Send(Command());
        V.Save(V.Data!.Authorize((await Audit())[0].Request, _f.Time.GetUtcNow()));
        V.Lock();
        Ran();
        _f.Keys.FailLoadAfter = _f.Keys.Loads + 2; // 讀帳密兩次成功，寫紀錄那次失敗
        Assert.Equal(BrokerError.Invalid, Error(await Send(Command())));
        Assert.False(Ran());
    }

    [Fact]
    public async Task 查詢只含五個欄位且可依環境篩選()
    {
        await Unlocked();
        var items = Assert.IsType<CredentialList>(await Send(new ListCredentials(null))).Items;
        Assert.Equal(["PRD", "Staging"], items.Select(i => i.Environment).Order());
        Assert.Single(Assert.IsType<CredentialList>(await Send(new ListCredentials("staging"))).Items);
        Assert.Equal(BrokerError.NotFound, Error(await Send(new ListCredentials("none"))));
        Assert.Empty(_approver.Asked);
    }

    [Fact]
    public async Task 上鎖且未記住時查詢回報已上鎖且不要求解鎖()
    {
        await Unlocked();
        V.Lock();
        Assert.Equal(BrokerError.Locked, Error(await Send(new ListCredentials(null))));
        Assert.Equal(0, _approver.UnlockRequests);
    }

    [Fact]
    public async Task 名稱對到多筆時列出識別碼且可用識別碼指定()
    {
        await Unlocked(_f.Entry("DB", host: "h1", account: "zzaccount"), _f.Entry("DB", host: "h2", account: "zzaccount"));
        var failed = Assert.IsType<Failed>(await Send(Command("db/staging")));
        Assert.Equal(BrokerError.NotFound, failed.Error);
        Assert.All(V.Data!.Entries, e => { Assert.Contains(e.Id, failed.Message); Assert.Contains(e.Host, failed.Message); });
        _approver.Answer = ApprovalAnswer.Once;
        Assert.Equal(new Exited(0), await Send(Command(V.Data!.Entries[1].Id)));
        Assert.Equal("h2", _approver.Asked[0].Use.Host);
    }

    [Fact]
    public async Task 任何回應都不含密碼且查詢與錯誤不含帳號()
    {
        await Unlocked(_f.Entry("DB", host: "h1", account: "zzaccount"), _f.Entry("DB", host: "h2", account: "zzaccount"), _f.Entry("One", account: "zzaccount"));
        _approver.Answer = ApprovalAnswer.Once;
        ClientMessage[] all = [new ListCredentials(null), new ListCredentials("zz"), Command("DB/Staging"), Command("zz/zz"), Command(""), Command("One/Staging", ["secret"]),
            Command("One/Staging") with { Executable = "none" }, Command("One/Staging") with { Variables = new() { ["X"] = "zz" } }];
        foreach (var m in all) await Send(m);
        var wire = new MemoryStream();
        foreach (var m in _sent) await Wire.WriteAsync(wire, m is Output o ? new Failed(0, Encoding.UTF8.GetString(o.Data)) : m, Ct);
        var text = Encoding.UTF8.GetString(wire.ToArray());
        Assert.DoesNotContain("zzsecret", text);
        Assert.DoesNotContain("zzaccount", text);
    }

    [Fact]
    public async Task 無效要求在詢問前就拒絕()
    {
        await Unlocked();
        Assert.Equal(BrokerError.Invalid, Error(await Send(Command() with { Executable = "no-such" })));
        Assert.Equal(BrokerError.Invalid, Error(await Send(Command() with { Variables = new() { ["X"] = "other" } })));
        Assert.Equal(BrokerError.Invalid, Error(await Send(Command() with { WorkingDirectory = "relative" })));
        Assert.Equal(BrokerError.Invalid, Error(await Send(Command(args: [new string('x', 40_000)]))));
        Assert.Empty(_approver.Asked);
    }

    [Fact]
    public async Task 詢問途中中斷就不啟動()
    {
        await Unlocked();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        _approver.OnAsk = (_, _) => { stop.Cancel(); return Task.FromResult(ApprovalAnswer.Once); };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Send(Command(), stop.Token));
        Assert.False(Ran());
    }

    [Fact]
    public async Task 多個要求依序詢問且排隊中的相同要求沿用剛給的授權()
    {
        await Unlocked();
        var answer = new TaskCompletionSource<ApprovalAnswer>();
        _approver.OnAsk = (_, _) => answer.Task;
        var (a, b) = (Send(Command()), Send(Command()));
        for (var i = 0; i < 100 && _approver.Asked.Count == 0; i++) await Task.Delay(10, Ct);
        await Task.Delay(100, Ct);
        Assert.Single(_approver.Asked);
        answer.SetResult(ApprovalAnswer.Hour);
        await Task.WhenAll(a, b);
        Assert.Single(_approver.Asked);
        Assert.Equal(2, _sent.OfType<Exited>().Count());
    }

    [Fact]
    public async Task 經真實pipe執行且中斷時取消()
    {
        await Unlocked();
        _approver.Answer = ApprovalAnswer.Once;
        var name = $"keywarden-test-{Guid.NewGuid():N}"[..30];
        await using var server = new PipeServer(name, _broker.HandleAsync);
        server.Start();
        async Task<NamedPipeClientStream> Connect()
        {
            var c = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await c.ConnectAsync(3000, Ct);
            return c;
        }

        await using (var c = await Connect())
        {
            await Wire.WriteAsync<ClientMessage>(c, Command(args: ["secret"]), Ct);
            var got = new List<ServerMessage>();
            while (await Wire.ReadAsync<ServerMessage>(c, Ct) is { } m) { got.Add(m); if (m is Exited or Failed) break; }
            Assert.Equal(new Exited(0), got[^1]);
            Assert.Contains("[REDACTED]", Encoding.UTF8.GetString([.. got.OfType<Output>().SelectMany(o => o.Data)]));
        }

        await using (var c = await Connect())
        {
            await c.WriteAsync(new byte[] { 2, 0, 0, 0, (byte)'{', (byte)'}' }, Ct);
            Assert.Equal(BrokerError.Invalid, Error((await Wire.ReadAsync<ServerMessage>(c, Ct))!));
        }

        var cancelled = new TaskCompletionSource();
        _approver.OnAsk = async (_, cancel) =>
        {
            try { await Task.Delay(-1, cancel); } finally { cancelled.SetResult(); }
            return ApprovalAnswer.Once;
        };
        var asked = _approver.Asked.Count;
        await using (var c = await Connect())
        {
            await Wire.WriteAsync<ClientMessage>(c, Command(), Ct);
            for (var i = 0; i < 300 && _approver.Asked.Count == asked; i++) await Task.Delay(10, Ct);
        }
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.False(Ran());
    }

    [Fact]
    public async Task 暫停期間新要求被拒絕()
    {
        await Unlocked();
        _approver.Answer = ApprovalAnswer.Once;
        Assert.True(_broker.TryPause());
        Assert.Contains("正在更新", Assert.IsType<Failed>(await Send(Command())).Message);
        Assert.Equal(BrokerError.NotRunning, Error(await Send(new ListCredentials(null))));
        Assert.Equal((0, false), (_approver.Asked.Count, Ran()));
        _broker.Resume();
        Assert.Equal(new Exited(0), await Send(Command()));
    }

    [AvaloniaFact]
    public async Task 等待核准或執行中時不能暫停()
    {
        await Unlocked();
        var answer = new TaskCompletionSource<ApprovalAnswer>();
        _approver.OnAsk = (_, _) => answer.Task;
        var running = Send(Command());
        await Ui.Until(() => _approver.Asked.Count == 1);
        Assert.False(_broker.TryPause());
        answer.SetResult(ApprovalAnswer.Once);
        await running;
        Assert.True(_broker.TryPause());
    }

    [AvaloniaFact]
    public async Task 要求被中斷後可以暫停()
    {
        await Unlocked();
        using var cancel = new CancellationTokenSource();
        _approver.OnAsk = async (_, c) => { await Task.Delay(Timeout.Infinite, c); return ApprovalAnswer.Deny; };
        var running = Send(Command(), cancel.Token);
        await Ui.Until(() => _approver.Asked.Count == 1);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        Assert.True(_broker.TryPause());
    }

    [Fact]
    public void 決定的文字不含密碼()
    {
        var type = typeof(BrokerService).GetNestedType("Decision", System.Reflection.BindingFlags.NonPublic)!;
        var decision = Activator.CreateInstance(type, UseOutcome.Allowed, UseRequest.For(_f.Entry(), "/t", [], "/w", new Dictionary<string, string>()), "zzsecret")!;
        Assert.DoesNotContain("zzsecret", decision.ToString());
        Assert.Contains("Allowed", decision.ToString());
    }

    [Fact]
    public async Task 刪除的帳密不能使用且復原後要重新核准()
    {
        await Unlocked();
        _approver.Answer = ApprovalAnswer.Hour;
        await Send(Command());
        var entry = V.Data!.Entries.Single(e => e.Id == _approver.Asked[0].Use.EntryId);
        V.Save(V.Data.Delete(entry.Id, _f.Time.GetUtcNow()));
        Assert.Empty(_broker.Grants);
        Assert.Equal(BrokerError.NotFound, Assert.IsType<Failed>(await Send(Command())).Error);
        V.Save(V.Data!.Restore(entry.Id, _f.Time.GetUtcNow()));
        _approver.Answer = ApprovalAnswer.Deny;
        Assert.Equal(BrokerError.Denied, Assert.IsType<Failed>(await Send(Command())).Error);
        Assert.Equal(2, _approver.Asked.Count);
    }

    [Fact]
    public async Task 詢問期間刪除時不執行()
    {
        await Unlocked();
        _approver.Answer = ApprovalAnswer.Once;
        _approver.OnAsk = (r, _) => { V.Save(V.Data!.Delete(r.Use.EntryId, _f.Time.GetUtcNow())); return Task.FromResult(ApprovalAnswer.Once); };
        Assert.Equal(BrokerError.NotFound, Assert.IsType<Failed>(await Send(Command())).Error);
        Assert.False(Ran());
    }

    void DeleteAndRestore(string id)
    {
        V.Save(V.Data!.Delete(id, _f.Time.GetUtcNow()));
        V.Save(V.Data!.Restore(id, _f.Time.GetUtcNow()));
    }

    [Fact]
    public async Task 詢問期間刪除又復原時舊核准無效()
    {
        await Unlocked();
        _approver.OnAsk = (r, _) => { DeleteAndRestore(r.Use.EntryId); return Task.FromResult(ApprovalAnswer.Hour); };
        Assert.Equal(BrokerError.Invalid, Error(await Send(Command())));
        Assert.False(Ran());
        Assert.Empty(_broker.Grants);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task 寫紀錄期間刪除時不執行(bool restore)
    {
        await Unlocked();
        _approver.Answer = ApprovalAnswer.Once;
        var done = false;
        _broker.Changed += () =>
        {
            if (done) return;
            done = true;
            var id = _approver.Asked[0].Use.EntryId;
            if (restore) DeleteAndRestore(id); else V.Save(V.Data!.Delete(id, _f.Time.GetUtcNow()));
        };
        Assert.Equal(BrokerError.Invalid, Error(await Send(Command())));
        Assert.False(Ran());
        Assert.Equal(UseOutcome.Failed, Assert.Single(await Audit()).Outcome);
    }

    [Fact]
    public async Task 刪除別筆不影響等待中的核准()
    {
        await Unlocked();
        _approver.OnAsk = (r, _) => { DeleteAndRestore(V.Data!.Entries.First(e => e.Id != r.Use.EntryId).Id); return Task.FromResult(ApprovalAnswer.Once); };
        Assert.Equal(new Exited(0), await Send(Command()));
        Assert.True(Ran());
    }

    [Fact]
    public async Task 還原備份後限時允許與等待中的核准都失效()
    {
        await Unlocked();
        V.Save(V.Data!);
        _approver.Answer = ApprovalAnswer.Hour;
        await Send(Command());
        Assert.True(Ran());
        V.RestoreBackup(V.ListBackups()[0]);
        Assert.Empty(_broker.Grants);
        await V.UnlockAsync(VaultFixture.Password);
        _approver.OnAsk = async (_, _) => { V.RestoreBackup(V.ListBackups()[0]); await V.UnlockAsync(VaultFixture.Password); return ApprovalAnswer.Once; };
        Assert.Equal(BrokerError.Invalid, Error(await Send(Command())));
        Assert.False(Ran());
    }
}
