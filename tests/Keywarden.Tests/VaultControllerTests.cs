using Keywarden.App;
using Keywarden.Core;
using Keywarden.Core.Keys;
using Keywarden.Core.Vault;

namespace Keywarden.Tests;

public sealed class VaultControllerTests : IDisposable
{
    const string Password = VaultFixture.Password, Next = "second password 2";
    readonly VaultFixture _f = new();
    VaultController V => _f.Vault;
    public void Dispose() => _f.Dispose();

    async Task Unlocked() { _f.CreateFile(_f.Entry()); await V.UnlockAsync(Password); }

    [Fact]
    public async Task 狀態依序為沒有檔案已解鎖已上鎖()
    {
        var changes = 0;
        V.StateChanged += () => changes++;
        Assert.Equal(VaultState.Missing, V.State);
        await V.CreateAsync(Password);
        Assert.Equal(VaultState.Unlocked, V.State);
        V.Lock();
        Assert.Equal((VaultState.Locked, null, 2), (V.State, V.Data, changes));
        V.Lock();
        Assert.Equal(2, changes);
    }

    [Fact]
    public async Task 閒置15分鐘上鎖且Data為Null()
    {
        await Unlocked();
        _f.Time.Advance(new TimeSpan(0, 14, 59));
        Assert.NotNull(V.Data);
        _f.Time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal((VaultState.Locked, null), (V.State, V.Data));
    }

    [Fact]
    public async Task Touch會重新計時()
    {
        await Unlocked();
        _f.Time.Advance(TimeSpan.FromMinutes(14));
        V.Touch();
        _f.Time.Advance(TimeSpan.FromMinutes(14));
        Assert.Equal(VaultState.Unlocked, V.State);
        _f.Time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(VaultState.Locked, V.State);
    }

    [Fact]
    public async Task 變更上鎖分鐘數立即生效()
    {
        await Unlocked();
        V.UpdateSettings(V.Settings with { AutoLockMinutes = 2 });
        _f.Time.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(VaultState.Locked, V.State);
    }

    [Fact]
    public async Task 解鎖途中要求上鎖則不解鎖()
    {
        _f.CreateFile();
        var unlocking = V.UnlockAsync(Password);
        V.Lock();
        await unlocking;
        Assert.Equal(VaultState.Locked, V.State);
    }

    [Fact]
    public async Task 目前的主密碼不對就不能變更()
    {
        await Unlocked();
        await Assert.ThrowsAsync<VaultRuleException>(() => V.ChangePasswordAsync("wrong password!", Next));
        Assert.True(await V.VerifyPasswordAsync(Password));
    }

    [Fact]
    public async Task 上鎖後存檔會拋錯()
    {
        await Unlocked();
        var data = V.Data!;
        V.Lock();
        Assert.Throws<InvalidOperationException>(() => V.Save(data));
    }

    [Fact]
    public async Task 還原備份後要重新解鎖()
    {
        await Unlocked();
        V.Save(V.Data!.Upsert(_f.Entry("NP")));
        V.RestoreBackup(V.ListBackups()[0]);
        Assert.Equal(VaultState.Locked, V.State);
        await V.UnlockAsync(Password);
        Assert.Equal("資料庫", Assert.Single(V.Data!.Entries).Name);
    }

    [Theory, InlineData("not json", 15), InlineData("""{"AutoLockMinutes":0}""", 1), InlineData("""{"AutoLockMinutes":9999}""", 240), InlineData("""{"AutoLockMinutes":30}""", 30)]
    public void 設定檔損壞或超出範圍時使用合理值(string json, int minutes) =>
        Assert.Equal(minutes, new SettingsStore(_f.Dir.Write("s.json", json)).Current.AutoLockMinutes);

    [Fact]
    public void 設定存檔後可讀回()
    {
        new SettingsStore(_f.Dir["new/s.json"]).Save(new(true, 30));
        Assert.Equal(new Settings(true, 30), new SettingsStore(_f.Dir["new/s.json"]).Current);
    }

    [Fact]
    public async Task 變更主密碼途中存檔不會遺失修改()
    {
        await Unlocked();
        for (var i = 0; i < 5; i++)
        {
            var (from, to) = i % 2 == 0 ? (Password, Next) : (Next, Password);
            var change = V.ChangePasswordAsync(from, to);
            V.Save(V.Data!.Upsert(_f.Entry($"n{i}")));
            await change;
            using var s = _f.Store.Unlock(to);
            Assert.Equal(i + 2, s.Data.Entries.Length);
        }
    }

    [Fact]
    public async Task 驗證密碼途中上鎖不會變成程式錯誤()
    {
        _f.CreateFile();
        for (var i = 0; i < 20; i++)
        {
            await V.UnlockAsync(Password);
            var verify = V.VerifyPasswordAsync(Password);
            V.Lock();
            try { await verify; } catch (VaultRuleException e) { Assert.Contains("已上鎖", e.Message); }
        }
    }

    [Fact]
    public async Task 變更主密碼途中還原備份時結果前後一致()
    {
        await Unlocked();
        V.Save(V.Data!.Upsert(_f.Entry("之後加的")));
        var backup = V.ListBackups()[0];
        var change = V.ChangePasswordAsync(Password, Next);
        var restored = false;
        try { V.RestoreBackup(backup); restored = true; } catch (IOException) { }
        try { await change; } catch (VaultRuleException) { }
        using var s = _f.Store.Unlock(restored ? Password : Next);
        Assert.Equal(!restored, s.Data.Entries.Any(e => e.Name == "之後加的"));
    }

    [Fact]
    public async Task 補寫紀錄失敗時保留到下次解鎖()
    {
        await Unlocked();
        V.Lock();
        var record = new Keywarden.Core.Broker.AuditRecord(_f.Time.GetUtcNow(), "測試", Keywarden.Core.Broker.UseRequest.For(_f.Entry(), "/t", [], "/w", new Dictionary<string, string>()), Keywarden.Core.Broker.UseOutcome.Denied, null);
        await V.AuditAsync(s => s.AppendAudit(record));
        var fail = _f.Dir["home/audit.kwa"];
        Directory.CreateDirectory(fail); // 同名目錄讓寫入失敗
        await V.UnlockAsync(Password);
        V.Lock();
        Directory.Delete(fail);
        await V.UnlockAsync(Password);
        Assert.Single(V.ReadAudit());
    }

    [Fact]
    public async Task 變更主密碼前就記下舊金鑰()
    {
        await Unlocked();
        var old = SealedFile.KeyId(_f.Store.ReadSealed())!;
        string? during = null;
        V.SettingsChanged += () => during ??= SealedFile.KeyId(_f.Store.ReadSealed());
        await V.ChangePasswordAsync(Password, Next);
        Assert.Equal(old, during); // 記錄時檔案還沒換，途中結束也不會漏記
        Assert.Equal([old], _f.Settings.Current.RetiredKeys);
        await Assert.ThrowsAsync<VaultRuleException>(() => V.ChangePasswordAsync("wrong password!", Password));
        await Assert.ThrowsAsync<VaultRuleException>(() => V.ChangePasswordAsync(Next, "short"));
        Assert.Equal([old], _f.Settings.Current.RetiredKeys);
    }

    [Fact]
    public async Task 解鎖途中還原不會把舊內容寫回去()
    {
        await Unlocked();
        V.Save(V.Data!.Upsert(_f.Entry("之後加的")));
        var backup = _f.Dir["copy.kwv"];
        File.Copy(V.ListBackups()[0].Path, backup);
        V.Lock();
        for (var i = 0; i < 30; i++)
        {
            using (var s = _f.Store.Unlock(Password)) s.Save(s.Data.Upsert(_f.Entry($"之後加的{i}")));
            var unlock = V.UnlockAsync(Password);
            await Task.Delay(i % 15, TestContext.Current.CancellationToken);
            await V.RestoreFileAsync(backup);
            await unlock;
            Assert.Equal(VaultState.Locked, V.State);
            using var opened = _f.Store.Unlock(Password);
            Assert.Equal("資料庫", Assert.Single(opened.Data.Entries).Name);
        }
    }

    [Fact]
    public async Task 等待的工作在上鎖時放開畫面()
    {
        await Unlocked();
        Assert.Equal(1, await V.WhileUnlocked(Task.FromResult(1)));
        var stuck = new TaskCompletionSource<int>();
        var waiting = V.WhileUnlocked(stuck.Task);
        Assert.False(waiting.IsCompleted);
        V.Lock();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => V.WhileUnlocked(stuck.Task)); // 本來就鎖著
    }

    [Fact]
    public async Task 過期的最近刪除在解鎖與存檔時清除()
    {
        await Unlocked();
        V.Save(V.Data!.Delete(V.Data.Entries[0].Id, _f.Time.GetUtcNow()));
        V.Lock();
        _f.Time.Advance(TimeSpan.FromDays(29));
        await V.UnlockAsync(Password);
        Assert.Single(V.Data!.Deleted);
        V.UpdateSettings(V.Settings with { AutoLockMinutes = 240 });
        V.Lock();
        _f.Time.Advance(TimeSpan.FromDays(1));
        await V.UnlockAsync(Password);
        Assert.Empty(V.Data!.Deleted);
        using (var file = _f.Store.Unlock(Password)) Assert.Empty(file.Data.Deleted); // 檔案裡也清掉
        V.Save(V.Data with { Deleted = [new(_f.Entry() with { Id = "old222" }, _f.Time.GetUtcNow() - DeletedEntry.Keep)] });
        Assert.Empty(V.Data!.Deleted);
    }

    [Fact]
    public async Task 清除過期項目存不了檔仍能解鎖()
    {
        await Unlocked();
        V.Save(V.Data!.Delete(V.Data.Entries[0].Id, _f.Time.GetUtcNow()));
        V.Lock();
        _f.Time.Advance(TimeSpan.FromDays(31));
        var path = Directory.GetFiles(_f.Dir["home"], "*.kwv").Single();
        Assert.SkipUnless(OperatingSystem.IsWindows(), "以 Windows 的檔案鎖定模擬");
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) await V.UnlockAsync(Password);
        Assert.Equal(VaultState.Unlocked, V.State);
        Assert.Single(V.Data!.Deleted);
    }

    [Fact]
    public async Task 變更主密碼時清除過期的最近刪除()
    {
        await Unlocked();
        V.UpdateSettings(V.Settings with { AutoLockMinutes = 240 });
        V.Save(V.Data!.Delete(V.Data.Entries[0].Id, _f.Time.GetUtcNow() - DeletedEntry.Keep + TimeSpan.FromMinutes(1)));
        Assert.Single(V.Data!.Deleted);
        _f.Time.Advance(TimeSpan.FromMinutes(1));
        await V.ChangePasswordAsync(Password, "another password 1");
        Assert.Empty(V.Data!.Deleted);
    }
}
