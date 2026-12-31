using Keywarden.App;
using Keywarden.Core.Keys;

namespace Keywarden.Tests;

/// <summary><see cref="VaultController"/> 的 Hello 解鎖、失效處理與從 0.4.0 升級。</summary>
public sealed class HelloControllerTests : IDisposable
{
    const string Password = VaultFixture.Password, Next = "second password 2";
    readonly VaultFixture _f = new();
    readonly List<HelloFollowUp> _followUps = [];
    VaultController V => _f.Vault;
    static CancellationToken Ct => TestContext.Current.CancellationToken;

    public HelloControllerTests() => V.FollowUp += _followUps.Add;
    public void Dispose() => _f.Dispose();

    async Task Prompted(int count = 1) { for (var i = 0; i < 500 && _f.UserKey.Prompts < count; i++) await Task.Delay(10, Ct); Assert.Equal(count, _f.UserKey.Prompts); }
    static Task<HelloResult> Soon(Task<HelloResult> t) => t.WaitAsync(TimeSpan.FromSeconds(5), Ct);
    bool PasswordWorks(string password) { using var s = _f.Store.Unlock(password); return true; }

    [Fact]
    public async Task 開啟後可用Hello解鎖()
    {
        await _f.LockedWithHello(_f.Entry());
        Assert.Equal((true, UnlockMethod.Hello), (V.HelloEnabled, await V.GetUnlockMethodAsync()));
        Assert.Equal(HelloResult.Unlocked, await V.UnlockWithHelloAsync(true, Ct));
        Assert.Single(V.Data!.Entries);
        Assert.Equal(1, _f.UserKey.Prompts);
        Assert.Empty(_followUps);
    }

    [Fact]
    public async Task 取消後維持上鎖且不再自動跳直到重設或再次上鎖()
    {
        await _f.LockedWithHello();
        _f.UserKey.Fail = UserKeyError.Canceled;
        Assert.True(V.AutoPrompt);
        Assert.Equal(HelloResult.Canceled, await V.UnlockWithHelloAsync(true, Ct));
        Assert.Equal((VaultState.Locked, false, true), (V.State, V.AutoPrompt, V.HelloEnabled));
        V.ResetAutoPrompt();
        Assert.True(V.AutoPrompt);
        await V.UnlockWithHelloAsync(true, Ct);
        Assert.False(V.AutoPrompt);
        await V.UnlockAsync(Password);
        V.Lock();
        Assert.True(V.AutoPrompt);
    }

    [Fact]
    public async Task 暫時不能用時保留設定()
    {
        await _f.LockedWithHello();
        _f.UserKey.Fail = UserKeyError.Unavailable;
        Assert.Equal(HelloResult.Unavailable, await V.UnlockWithHelloAsync(true, Ct));
        await V.UnlockAsync(Password);
        Assert.True(V.HelloEnabled);
        Assert.Empty(_followUps);
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task 驗證途中上鎖即使通過也不解鎖(bool closable)
    {
        await _f.LockedWithHello();
        var pass = _f.UserKey.Hold(closable);
        var unlock = V.UnlockWithHelloAsync(true, Ct);
        await Prompted();
        V.Lock();
        pass();
        Assert.Equal(HelloResult.Superseded, await Soon(unlock));
        Assert.Equal((VaultState.Locked, true), (V.State, V.AutoPrompt));
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task 要求全部離開後才通過不解鎖(bool closable)
    {
        await _f.LockedWithHello();
        var pass = _f.UserKey.Hold(closable);
        using CancellationTokenSource a = new(), b = new();
        Task<HelloResult> first = V.UnlockWithHelloAsync(false, a.Token), second = V.UnlockWithHelloAsync(false, b.Token);
        await Prompted();
        a.Cancel();
        Assert.Equal(HelloResult.Superseded, await Soon(first));
        Assert.False(second.IsCompleted);
        b.Cancel();
        Assert.Equal(HelloResult.Superseded, await Soon(second));
        pass();
        await Task.Delay(100, Ct);
        Assert.Equal((VaultState.Locked, true), (V.State, V.AutoPrompt));
        _f.UserKey.OnPrompt = null;
        Assert.Equal(HelloResult.Unlocked, await Soon(V.UnlockWithHelloAsync(true, Ct)));
    }

    [Fact]
    public async Task 使用者接手後要求離開仍會解鎖()
    {
        await _f.LockedWithHello();
        var pass = _f.UserKey.Hold();
        using var request = new CancellationTokenSource();
        var asked = V.UnlockWithHelloAsync(false, request.Token);
        await Prompted();
        var user = V.UnlockWithHelloAsync(true, Ct);
        request.Cancel();
        await Soon(asked);
        pass();
        Assert.Equal(HelloResult.Unlocked, await Soon(user));
        Assert.Equal(1, _f.UserKey.Prompts);
    }

    [Fact]
    public async Task 同時多次要求只驗證一次()
    {
        await _f.LockedWithHello();
        var pass = _f.UserKey.Hold();
        var all = Enumerable.Range(0, 5).Select(i => V.UnlockWithHelloAsync(i % 2 == 0, Ct)).ToList();
        await Prompted();
        pass();
        Assert.All(await Task.WhenAll(all), r => Assert.Equal(HelloResult.Unlocked, r));
        Assert.Equal(1, _f.UserKey.Prompts);
    }

    [Fact]
    public async Task 驗證途中改用主密碼或還原備份()
    {
        await _f.LockedWithHello(_f.Entry());
        var pass = _f.UserKey.Hold(false);
        var unlock = V.UnlockWithHelloAsync(true, Ct);
        await Prompted();
        await V.UnlockAsync(Password);
        pass();
        await Soon(unlock);
        Assert.Equal(VaultState.Unlocked, V.State);
        V.Lock();
        pass = _f.UserKey.Hold(false);
        unlock = V.UnlockWithHelloAsync(true, Ct);
        await Prompted(2);
        V.RestoreBackup(V.ListBackups()[0]);
        pass();
        Assert.Equal(HelloResult.Superseded, await Soon(unlock));
        Assert.Equal(VaultState.Locked, V.State);
    }

    [Fact]
    public async Task 硬體金鑰不見後以主密碼解鎖會要求重新設定()
    {
        await _f.LockedWithHello();
        _f.UserKey.Hardware = null;
        Assert.Equal(HelloResult.Lost, await V.UnlockWithHelloAsync(true, Ct));
        Assert.Equal(UnlockMethod.Password, await V.GetUnlockMethodAsync());
        await V.UnlockAsync(Password);
        Assert.Equal([HelloFollowUp.Renew], _followUps);
        Assert.Equal(HelloResult.Unlocked, await V.EnableHelloAsync());
        V.Lock();
        Assert.Equal(HelloResult.Unlocked, await V.UnlockWithHelloAsync(true, Ct));
    }

    [Fact]
    public async Task 還原備份使金鑰不符時同樣處理()
    {
        await _f.LockedWithHello(_f.Entry());
        var backup = _f.Dir["old.kwv"];
        File.Copy(_f.Store.FilePath, backup);
        await V.UnlockAsync(Password);
        Assert.Null(await V.ChangePasswordAsync(Password, Next));
        await V.RestoreFileAsync(backup);
        Assert.Equal(HelloResult.Lost, await V.UnlockWithHelloAsync(true, Ct));
        await V.UnlockAsync(Password);
        Assert.Equal([HelloFollowUp.Renew], _followUps);
    }

    [Fact]
    public async Task 變更主密碼後重新包住並可用Hello解鎖()
    {
        await _f.LockedWithHello();
        await V.UnlockAsync(Password);
        Assert.Null(await V.ChangePasswordAsync(Password, Next));
        Assert.Equal(1, _f.UserKey.Prompts);
        V.Lock();
        Assert.Equal(HelloResult.Unlocked, await V.UnlockWithHelloAsync(true, Ct));
    }

    [Fact]
    public async Task 變更主密碼時沒完成驗證會關閉Hello並說明且新密碼有效()
    {
        await _f.LockedWithHello();
        await V.UnlockAsync(Password);
        _f.UserKey.Fail = UserKeyError.Canceled;
        var warning = await V.ChangePasswordAsync(Password, Next);
        Assert.Contains("主密碼已變更", warning);
        Assert.Contains(UserKeys.Name, warning);
        Assert.Equal((false, null), (V.HelloEnabled, _f.UserKey.Hardware));
        Assert.True(PasswordWorks(Next));
    }

    [Theory, InlineData(UserKeyError.Canceled, HelloResult.Canceled), InlineData(UserKeyError.Unavailable, HelloResult.Unavailable)]
    public async Task 設定時沒完成驗證就維持關閉(UserKeyError error, HelloResult result)
    {
        _f.CreateFile();
        await V.UnlockAsync(Password);
        _f.UserKey.Fail = error;
        Assert.Equal(result, await V.EnableHelloAsync());
        Assert.Equal((false, VaultState.Unlocked), (V.HelloEnabled, V.State));
    }

    [Fact]
    public async Task 設定途中上鎖就不開啟()
    {
        _f.CreateFile();
        await V.UnlockAsync(Password);
        _f.UserKey.Hold();
        var enable = V.EnableHelloAsync();
        await Prompted();
        V.Lock();
        Assert.Equal(HelloResult.Superseded, await Soon(enable));
        Assert.False(V.HelloEnabled);
    }

    [Fact]
    public async Task 關閉後改用主密碼()
    {
        await _f.LockedWithHello();
        await V.UnlockAsync(Password);
        await V.DisableHelloAsync();
        Assert.Equal((false, null), (V.HelloEnabled, _f.UserKey.Hardware));
        V.Lock();
        Assert.Equal(UnlockMethod.Password, await V.GetUnlockMethodAsync());
    }

    [Fact]
    public async Task 升級時以舊金鑰完成設定並刪除舊金鑰()
    {
        _f.CreateLegacy(_f.Entry());
        Assert.Equal(UnlockMethod.Upgrade, await V.GetUnlockMethodAsync());
        Assert.Equal(HelloResult.Unlocked, await V.UnlockWithHelloAsync(true, Ct));
        Assert.Single(V.Data!.Entries);
        Assert.Equal((null, false, true), (_f.Keys.Key, V.Settings.RememberComputer, V.HelloEnabled));
        V.Lock();
        Assert.Equal(HelloResult.Unlocked, await V.UnlockWithHelloAsync(true, Ct));
    }

    [Theory, InlineData(UserKeyError.Canceled), InlineData(UserKeyError.Unavailable)]
    public async Task 升級沒完成時舊金鑰仍在且可再試(UserKeyError error)
    {
        _f.CreateLegacy();
        _f.UserKey.Fail = error;
        await V.UnlockWithHelloAsync(true, Ct);
        Assert.Equal((VaultState.Locked, true, false), (V.State, V.Settings.RememberComputer, V.HelloEnabled));
        Assert.NotNull(_f.Keys.Key);
        _f.UserKey.Fail = null;
        Assert.Equal(HelloResult.Unlocked, await V.UnlockWithHelloAsync(true, Ct));
    }

    [Fact]
    public async Task 升級最後沒刪掉舊金鑰時下次解鎖再刪()
    {
        _f.CreateLegacy();
        _f.Keys.FailDelete = true;
        Assert.Equal(HelloResult.Unlocked, await V.UnlockWithHelloAsync(true, Ct));
        Assert.True(V.Settings.RememberComputer); // 還記得有一把沒刪
        V.Lock();
        Assert.Equal(UnlockMethod.Hello, await V.GetUnlockMethodAsync());
        _f.Keys.FailDelete = false;
        await V.UnlockWithHelloAsync(true, Ct);
        Assert.Equal((null, false), (_f.Keys.Key, V.Settings.RememberComputer));
    }

    [Fact]
    public async Task 保管檔損壞時保留舊金鑰且還原後仍可升級()
    {
        _f.CreateLegacy(_f.Entry());
        var (file, copy) = (_f.Store.FilePath, _f.Dir["copy.kwv"]);
        File.Copy(file, copy);
        File.WriteAllBytes(file, File.ReadAllBytes(file)[..20]);
        Assert.Equal(HelloResult.Lost, await V.UnlockWithHelloAsync(true, Ct));
        Assert.NotNull(_f.Keys.Key); // 忘記主密碼的人只能靠它打開備份
        await V.RestoreFileAsync(copy);
        Assert.Equal(HelloResult.Unlocked, await V.UnlockWithHelloAsync(true, Ct));
        Assert.Single(V.Data!.Entries);
    }

    [Fact]
    public async Task 驗證通過後正在開檔時要求離開就不解鎖()
    {
        await _f.LockedWithHello();
        using var release = new ManualResetEventSlim();
        using var held = new ManualResetEventSlim();
        var gate = (Lock)typeof(VaultController).GetField("_gate", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(V)!;
        var holder = new Thread(() => { lock (gate) { held.Set(); release.Wait(5000, CancellationToken.None); } });
        holder.Start();
        held.Wait(Ct);
        using var gone = new CancellationTokenSource();
        var ended = new TaskCompletionSource();
        V.HelloEnded += _ => ended.TrySetResult();
        var unlock = V.UnlockWithHelloAsync(false, gone.Token);
        await Prompted();
        await Task.Delay(100, Ct); // 進入開檔
        gone.Cancel();
        Assert.Equal(HelloResult.Superseded, await Soon(unlock));
        release.Set();
        await ended.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Equal(VaultState.Locked, V.State);
    }

    [Fact]
    public async Task 設定途中上鎖後才通過也不開啟()
    {
        _f.CreateFile();
        await V.UnlockAsync(Password);
        var pass = _f.UserKey.Hold(false);
        var enable = V.EnableHelloAsync();
        await Prompted();
        V.Lock();
        pass();
        Assert.Equal(HelloResult.Superseded, await Soon(enable));
        Assert.Equal((false, null), (V.HelloEnabled, _f.UserKey.Hardware));
    }

    [Fact]
    public async Task 兩次設定重疊時上鎖就都作廢()
    {
        _f.CreateFile();
        await V.UnlockAsync(Password);
        var pass = _f.UserKey.Hold(false);
        var (first, second) = (V.EnableHelloAsync(), V.EnableHelloAsync());
        await Prompted();
        V.Lock();
        pass();
        Assert.Equal((HelloResult.Superseded, HelloResult.Superseded), (await Soon(first), await Soon(second)));
        Assert.Equal((false, 1), (V.HelloEnabled, _f.UserKey.Prompts));
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task 設定檔遺失時開啟Hello仍清掉舊金鑰(bool fail)
    {
        _f.CreateLegacy();
        V.UpdateSettings(V.Settings with { RememberComputer = false });
        await V.UnlockAsync(Password);
        _f.Keys.FailDelete = fail;
        Assert.Equal(HelloResult.Unlocked, await V.EnableHelloAsync());
        Assert.Equal((fail, fail), (_f.Keys.Key is not null, V.Settings.RememberComputer)); // 刪不掉就留下可重試的記錄
    }

    [Fact]
    public async Task 排隊等前一次驗證結束時再上鎖就作廢()
    {
        await _f.LockedWithHello();
        var pass = _f.UserKey.Hold(false);
        var first = V.UnlockWithHelloAsync(true, Ct);
        await Prompted();
        V.Lock();
        var second = V.UnlockWithHelloAsync(true, Ct);
        V.Lock();
        pass();
        Assert.Equal((HelloResult.Superseded, HelloResult.Superseded), (await Soon(first), await Soon(second)));
        Assert.Equal((VaultState.Locked, 1), (V.State, _f.UserKey.Prompts));
    }

    [Fact]
    public async Task 升級時舊金鑰已失效就改用主密碼()
    {
        _f.CreateLegacy();
        _f.Keys.Key = new byte[32];
        Assert.Equal(HelloResult.Lost, await V.UnlockWithHelloAsync(true, Ct));
        Assert.Equal((0, UnlockMethod.Password), (_f.UserKey.Prompts, await V.GetUnlockMethodAsync()));
        await V.UnlockAsync(Password);
        Assert.Equal([HelloFollowUp.Offer], _followUps);
    }

    [Fact]
    public async Task 沒有Hello時舊金鑰仍可按一下解鎖()
    {
        _f.CreateLegacy(_f.Entry());
        _f.UserKey.KeyStatus = UserKeyStatus.None;
        Assert.Equal(UnlockMethod.Legacy, await V.GetUnlockMethodAsync());
        Assert.True(await V.UnlockLegacyAsync());
        Assert.Single(V.Data!.Entries);
        Assert.NotNull(_f.Keys.Key);
        V.Lock();
        _f.Keys.Key = new byte[32];
        Assert.False(await V.UnlockLegacyAsync());
        Assert.Equal(UnlockMethod.Password, await V.GetUnlockMethodAsync());
    }

    [Theory, InlineData(UserKeyStatus.Unavailable, UnlockMethod.Password), InlineData(UserKeyStatus.Available, UnlockMethod.Upgrade)]
    public async Task 不確定沒有Hello時舊金鑰不能按一下解鎖(UserKeyStatus status, UnlockMethod method)
    {
        _f.CreateLegacy();
        _f.UserKey.KeyStatus = status;
        Assert.Equal(method, await V.GetUnlockMethodAsync());
        Assert.False(await V.UnlockLegacyAsync());
        Assert.Equal((VaultState.Locked, 0), (V.State, _f.Keys.Loads));
    }

    [Theory, InlineData(UserKeyStatus.Available, true), InlineData(UserKeyStatus.None, false), InlineData(UserKeyStatus.Unavailable, false)]
    public async Task 主密碼解鎖後刪除舊金鑰並在能用時提議設定(UserKeyStatus status, bool offer)
    {
        _f.CreateLegacy();
        _f.UserKey.KeyStatus = status;
        await V.UnlockAsync(Password);
        Assert.Equal((null, false), (_f.Keys.Key, V.Settings.RememberComputer));
        Assert.Equal(offer ? [HelloFollowUp.Offer] : [], _followUps);
    }

    [Fact]
    public async Task 變更主密碼或在設定頁關閉後刪除舊金鑰()
    {
        _f.CreateLegacy();
        _f.UserKey.KeyStatus = UserKeyStatus.None;
        await V.UnlockLegacyAsync();
        Assert.Null(await V.ChangePasswordAsync(Password, Next));
        Assert.Equal((null, false), (_f.Keys.Key, V.Settings.RememberComputer));
        _f.Keys.Key = new byte[32];
        V.UpdateSettings(V.Settings with { RememberComputer = true });
        await V.DisableHelloAsync();
        Assert.Equal((null, false), (_f.Keys.Key, V.Settings.RememberComputer));
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task 上鎖時讀取不會取用舊金鑰也不會驗證(bool legacy)
    {
        if (legacy) _f.CreateLegacy(_f.Entry()); else await _f.LockedWithHello(_f.Entry());
        _f.UserKey.KeyStatus = UserKeyStatus.None;
        Assert.Null(await V.ReadAsync());
        Assert.False(await V.AuditAsync(_ => Assert.Fail("不該開啟")));
        Assert.Equal((0, 0), (_f.Keys.Loads, _f.UserKey.Prompts));
    }

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public async Task 系統呼叫不在畫面執行緒()
    {
        _f.CreateLegacy();
        await V.UnlockWithHelloAsync(true, Ct);
        await V.DisableHelloAsync();
        Assert.DoesNotContain(Environment.CurrentManagedThreadId, _f.Keys.Threads.Concat(_f.UserKey.Threads));
    }
}
