using Keywarden.App;
using Keywarden.App.Broker;
using Keywarden.Core.Broker;
using Keywarden.Core.Keys;
using Keywarden.Core.Vault;

namespace Keywarden.Tests;

/// <summary>上鎖時程式與 AI 的要求：從 Broker 到驗證，用真實的 <see cref="UiApprover"/>，只有核准視窗是假的。</summary>
public sealed class HelloRequestTests : IDisposable
{
    /// <summary>解鎖走真實流程，核准由測試決定。</summary>
    sealed class Approver(UiApprover ui) : IApprover
    {
        public ApprovalAnswer Answer = ApprovalAnswer.Deny;
        public int Asked;
        public Task<ApprovalAnswer> AskAsync(ApprovalRequest request, CancellationToken cancel) { Interlocked.Increment(ref Asked); return Task.FromResult(Answer); }
        public Task<bool> RequestUnlockAsync(string? source, CancellationToken cancel) => ui.RequestUnlockAsync(source, cancel);
    }

    readonly VaultFixture _f = new();
    readonly Approver _approver;
    readonly BrokerService _broker;
    readonly List<string> _notices = [];
    bool _screenLocked;
    VaultController V => _f.Vault;
    static CancellationToken Ct => TestContext.Current.CancellationToken;

    public HelloRequestTests()
    {
        _approver = new(new UiApprover(V, n => { lock (_notices) _notices.Add(n); }, _f.Time, () => _screenLocked));
        _broker = new(V, _approver, _f.Time);
    }

    public void Dispose() => _f.Dispose();

    async Task<ServerMessage> Send(ClientMessage message, CancellationToken? cancel = null)
    {
        ServerMessage? last = null;
        await _broker.HandleAsync(message, m => { last = m; return Task.CompletedTask; }, cancel ?? Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct);
        return last!;
    }

    RunCommand Command => new("DB/Staging", CommandRunnerTests.Tool, ["touch", _f.Dir["ran"]], _f.Dir.Root, new() { ["KW_PASSWORD"] = "password" }, CommandRunnerTests.Env, "測試");
    bool Ran => File.Exists(_f.Dir["ran"]);
    static BrokerError Error(ServerMessage m) => Assert.IsType<Failed>(m).Error;
    async Task Until(Func<bool> condition) { for (var i = 0; i < 500 && !condition(); i++) await Task.Delay(10, Ct); Assert.True(condition()); }

    /// <summary>已事先授權 <see cref="Command"/>，停在上鎖。</summary>
    async Task Authorized()
    {
        await _f.LockedWithHello(_f.Entry("DB"));
        await V.UnlockAsync(VaultFixture.Password);
        _approver.Answer = ApprovalAnswer.Once;
        Assert.Equal(new Exited(0), await Send(Command));
        V.Save(V.Data!.Authorize(V.ReadAudit()[0].Request, _f.Time.GetUtcNow()));
        V.Lock();
        File.Delete(_f.Dir["ran"]);
        (_approver.Answer, _approver.Asked) = (ApprovalAnswer.Deny, 0);
    }

    [Fact]
    public async Task 上鎖時事先授權的要求要先驗證()
    {
        await Authorized();
        var pass = _f.UserKey.Hold();
        var run = Send(Command);
        await Until(() => _f.UserKey.Prompts == 1);
        Assert.Equal((false, VaultState.Locked), (Ran, V.State));
        Assert.Contains("測試", Assert.Single(_notices));
        pass();
        Assert.Equal(new Exited(0), await run);
        Assert.Equal((true, 0, VaultState.Unlocked), (Ran, _approver.Asked, V.State));
    }

    [Fact]
    public async Task 上鎖時列清單也要驗證()
    {
        await _f.LockedWithHello(_f.Entry("DB"));
        Assert.Single(Assert.IsType<CredentialList>(await Send(new ListCredentials(null))).Items);
        Assert.Contains("列出", Assert.Single(_notices));
        Assert.Equal(1, _f.UserKey.Prompts);
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task 沒開Hello時列清單立即回報上鎖(bool legacy)
    {
        if (legacy) _f.CreateLegacy(_f.Entry()); else _f.CreateFile(_f.Entry());
        Assert.Equal(BrokerError.Locked, Error(await Send(new ListCredentials(null))));
        Assert.Equal((0, 0, 0), (_notices.Count, _f.Keys.Loads, _f.UserKey.Prompts));
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task 兩分鐘沒有驗證就拒絕且之後才通過不解鎖(bool closable)
    {
        await Authorized();
        var pass = _f.UserKey.Hold(closable);
        var run = Send(Command);
        await Until(() => _f.UserKey.Prompts == 1);
        _f.Time.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(BrokerError.Locked, Error(await run));
        await PassAndEnd(pass);
        Assert.Equal((VaultState.Locked, false), (V.State, Ran));
    }

    /// <summary>通過驗證，並等這次驗證真的結束。</summary>
    async Task PassAndEnd(Action pass)
    {
        pass();
        await V.UnlockWithHelloAsync(false, new CancellationToken(true));
        for (var i = 0; i < 10; i++) await Task.Delay(20, Ct);
    }

    [Fact]
    public async Task 呼叫端中斷後才通過不解鎖()
    {
        await Authorized();
        var pass = _f.UserKey.Hold(false);
        using var gone = new CancellationTokenSource();
        var run = Send(Command, gone.Token);
        await Until(() => _f.UserKey.Prompts == 1);
        gone.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        await PassAndEnd(pass);
        Assert.Equal((VaultState.Locked, false), (V.State, Ran));
    }

    [Fact]
    public async Task 取消後繼續等主密碼且新要求不再跳驗證()
    {
        await Authorized();
        _f.UserKey.Fail = UserKeyError.Canceled;
        var first = Send(Command);
        await Until(() => !V.AutoPrompt);
        var second = Send(new ListCredentials(null));
        await Until(() => { lock (_notices) return _notices.Count == 2; });
        Assert.Equal((1, false, false), (_f.UserKey.Prompts, first.IsCompleted, second.IsCompleted));
        await V.UnlockAsync(VaultFixture.Password);
        Assert.Equal(new Exited(0), await first);
        Assert.IsType<CredentialList>(await second);
    }

    [Fact]
    public async Task 螢幕鎖定時立即拒絕且不跳驗證()
    {
        await Authorized();
        _screenLocked = true;
        Assert.Equal(BrokerError.Locked, Error(await Send(Command)));
        Assert.Equal(BrokerError.Locked, Error(await Send(new ListCredentials(null))));
        Assert.Equal((0, 0, false), (_f.UserKey.Prompts, _notices.Count, Ran));
    }

    [Fact]
    public async Task 沒開Hello時螢幕鎖定照舊等主密碼()
    {
        _f.CreateFile(_f.Entry("DB"));
        _screenLocked = true;
        var run = Send(Command);
        await Until(() => { lock (_notices) return _notices.Count == 1; });
        await V.UnlockAsync(VaultFixture.Password);
        Assert.Equal(BrokerError.Denied, Error(await run));
    }

    [Fact]
    public async Task 多個要求共用一次驗證()
    {
        await Authorized();
        var pass = _f.UserKey.Hold();
        var all = Enumerable.Range(0, 3).Select(_ => Send(new ListCredentials(null))).ToList();
        await Until(() => { lock (_notices) return _notices.Count == 3 && _f.UserKey.Prompts == 1; });
        pass();
        Assert.All(await Task.WhenAll(all), m => Assert.IsType<CredentialList>(m));
        Assert.Equal(1, _f.UserKey.Prompts);
    }

    [Fact]
    public async Task 還留著舊金鑰時上鎖的要求不能取用()
    {
        _f.CreateLegacy(_f.Entry("DB"));
        var run = Send(Command);
        await Until(() => { lock (_notices) return _notices.Count == 1; });
        _f.Time.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(BrokerError.Locked, Error(await run));
        Assert.Equal((0, 0, false), (_f.Keys.Loads, _f.UserKey.Prompts, Ran));
    }

    [Fact]
    public async Task 開始執行的紀錄寫不進去時不執行()
    {
        await Authorized();
        await V.UnlockAsync(VaultFixture.Password);
        File.Delete(_f.Dir["home/audit.kwa"]);
        Directory.CreateDirectory(_f.Dir["home/audit.kwa"]); // 同名目錄讓寫入失敗
        Assert.Equal(BrokerError.Invalid, Error(await Send(Command)));
        Assert.False(Ran);
    }
}
