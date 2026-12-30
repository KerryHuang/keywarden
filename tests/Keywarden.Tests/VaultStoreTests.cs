using System.Text;
using Keywarden.Core;
using Keywarden.Core.Vault;
using Microsoft.Extensions.Time.Testing;

namespace Keywarden.Tests;

public sealed class VaultStoreTests : IDisposable
{
    const string Password = "first password 1", Next = "second password 2";
    readonly TempDir _dir = new();
    readonly FakeTimeProvider _time = new(new(2026, 12, 29, 9, 0, 0, TimeSpan.Zero));
    readonly VaultStore _store;

    public VaultStoreTests() => _store = new(_dir["home"], new(8192, 1), _time);
    public void Dispose() => _dir.Dispose();

    VaultData Data(string name) => VaultData.CreateDefault().Upsert(new("", name, "Dev", "db.example", "app", "zzsecret", "", _time.GetUtcNow()));

    VaultSession CreateWith(string name)
    {
        var session = _store.Create(Password);
        session.Save(Data(name));
        return session;
    }

    string NameAfterUnlock(string password = Password)
    {
        using var s = _store.Unlock(password);
        return Assert.Single(s.Data.Entries).Name;
    }

    [Fact]
    public void 建立後可用密碼與金鑰解鎖()
    {
        Assert.False(_store.Exists);
        using var session = CreateWith("資料庫");
        Assert.True(_store.Exists);
        Assert.Equal("資料庫", NameAfterUnlock());
        using var byKey = _store.UnlockWithKey(session.CopyDataKey());
        Assert.Equal("資料庫", Assert.Single(byKey.Data.Entries).Name);
    }

    [Fact]
    public void 主密碼少於12字元時拒絕()
    {
        Assert.Throws<VaultRuleException>(() => _store.Create("12345678901"));
        Assert.False(_store.Exists);
        using var s = _store.Create("123456789012");
        Assert.Throws<VaultRuleException>(() => s.ChangePassword("short"));
    }

    [Fact]
    public void 已有檔案時不能再建立()
    {
        CreateWith("資料庫").Dispose();
        Assert.Throws<InvalidOperationException>(() => _store.Create(Password));
        Assert.Equal("資料庫", NameAfterUnlock());
    }

    [Fact]
    public void 沒有檔案時解鎖會拋錯() => Assert.Throws<SealedFileException>(() => _store.Unlock(Password));

    [Fact]
    public void 只保留最近5份備份()
    {
        using var s = _store.Create(Password);
        for (var i = 0; i < 8; i++) { _time.Advance(TimeSpan.FromMinutes(1)); s.Save(Data($"n{i}")); }
        var backups = _store.ListBackups();
        Assert.Equal(5, backups.Count);
        Assert.Equal(new DateTimeOffset(2026, 12, 29, 9, 8, 0, TimeSpan.Zero), backups[0].CreatedAt);
        Assert.Equal(new DateTimeOffset(2026, 12, 29, 9, 4, 0, TimeSpan.Zero), backups[^1].CreatedAt);
    }

    [Fact]
    public void 同一時刻連續存檔也各有備份()
    {
        using var s = _store.Create(Password);
        for (var i = 0; i < 3; i++) s.Save(Data($"n{i}"));
        Assert.Equal(3, _store.ListBackups().Count);
    }

    [Fact]
    public void 存檔失敗時原檔與Data都不變()
    {
        using var s = CreateWith("舊");
        using (new FileStream(_store.FilePath + ".tmp", FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            Assert.ThrowsAny<IOException>(() => s.Save(Data("新")));
        Assert.Equal("舊", s.Data.Entries[0].Name);
        Assert.Equal("舊", NameAfterUnlock());
        s.Save(Data("新"));
        Assert.Equal("新", NameAfterUnlock());
    }

    [Fact]
    public void 殘留的暫存檔不影響開啟()
    {
        CreateWith("資料庫").Dispose();
        File.WriteAllText(_store.FilePath + ".tmp", "half");
        Assert.Equal("資料庫", NameAfterUnlock());
    }

    [Fact]
    public void 變更密碼後舊密碼與舊金鑰都失效且舊備份已刪除()
    {
        using var s = CreateWith("資料庫");
        var oldKey = s.CopyDataKey();
        s.ChangePassword(Next);
        Assert.Throws<SealedFileException>(() => _store.Unlock(Password));
        Assert.Throws<SealedFileException>(() => _store.UnlockWithKey(oldKey));
        Assert.Empty(_store.ListBackups());
        Assert.Equal("資料庫", NameAfterUnlock(Next));
        Assert.Equal((false, true), (s.VerifyPassword(Password), s.VerifyPassword(Next)));
        s.Save(Data("之後"));
        Assert.Equal("之後", NameAfterUnlock(Next));
    }

    [Fact]
    public void 損壞時可從備份還原且保留損壞檔()
    {
        using (var s = CreateWith("第一版")) { _time.Advance(TimeSpan.FromMinutes(1)); s.Save(Data("第二版")); }
        File.WriteAllText(_store.FilePath, "damaged");
        Assert.Throws<SealedFileException>(() => _store.Unlock(Password));
        _store.RestoreBackup(_store.ListBackups()[0]);
        Assert.Equal("第一版", NameAfterUnlock());
        Assert.Equal("damaged", File.ReadAllText(Assert.Single(Directory.GetFiles(_dir["home"], "vault.damaged-*.kwv"))));
    }

    [Fact]
    public void 目錄中沒有任何檔案含明文()
    {
        using var s = CreateWith("資料庫");
        s.Save(Data("資料庫"));
        var files = Directory.GetFiles(_dir["home"], "*", SearchOption.AllDirectories);
        Assert.True(files.Length >= 3);
        foreach (var f in files)
            foreach (var text in new[] { "zzsecret", "db.example", "資料庫", Password })
                Assert.Equal(-1, File.ReadAllBytes(f).AsSpan().IndexOf(Encoding.UTF8.GetBytes(text)));
    }

    [Fact]
    public void Dispose後不能再使用()
    {
        var s = CreateWith("資料庫");
        s.Dispose();
        Assert.Throws<ObjectDisposedException>(() => s.Save(Data("x")));
        Assert.Throws<ObjectDisposedException>(() => s.CopyDataKey());
        Assert.Throws<ObjectDisposedException>(() => s.Data);
    }

    [Fact]
    public void 自訂目錄的KeyService與預設不同()
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Assert.Equal("keywarden", new AppPaths(Path.Combine(root, "keywarden")).KeyService);
        Assert.Matches("^keywarden-[0-9A-F]{12}$", new AppPaths(_dir["a"]).KeyService);
        Assert.NotEqual(new AppPaths(_dir["a"]).KeyService, new AppPaths(_dir["b"]).KeyService);
    }

    [Fact]
    public void 舊備份刪不掉時存檔仍算成功()
    {
        using var s = _store.Create(Password);
        for (var i = 0; i < 5; i++) { _time.Advance(TimeSpan.FromMinutes(1)); s.Save(Data($"n{i}")); }
        _time.Advance(TimeSpan.FromMinutes(1));
        using (new FileStream(_store.ListBackups()[^1].Path, FileMode.Open, FileAccess.Read, FileShare.Read)) s.Save(Data("最新"));
        Assert.Equal("最新", s.Data.Entries[0].Name);
        Assert.Equal("最新", NameAfterUnlock());
    }

    [Fact]
    public void 變更密碼後舊備份刪不掉時要警告且新密碼有效()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 會因檔案被開啟而刪不掉");
        using var s = CreateWith("資料庫");
        string? warning;
        using (new FileStream(_store.ListBackups()[0].Path, FileMode.Open, FileAccess.Read, FileShare.Read)) warning = s.ChangePassword(Next);
        Assert.Contains("舊密碼", warning);
        s.Save(Data("之後"));
        Assert.Equal("之後", NameAfterUnlock(Next));
    }

    [Fact]
    public void 匯出不會動到使用者既有的暫存檔()
    {
        var target = _dir["out.csv"];
        File.WriteAllText(target + ".tmp", "使用者的檔案");
        AtomicFile.Write(target, [1, 2]);
        Assert.Equal("使用者的檔案", File.ReadAllText(target + ".tmp"));
        Assert.Equal([1, 2], File.ReadAllBytes(target));
        Assert.Equal(2, Directory.GetFiles(_dir.Root).Length);
    }

    [Fact]
    public void 還原備份後舊授權不再生效()
    {
        using (var s = CreateWith("資料庫"))
        {
            var request = Keywarden.Core.Broker.UseRequest.For(s.Data.Entries[0], "/bin/tool", [], "/w", new Dictionary<string, string>());
            var env = s.Data.FindEnvironment(s.Data.Entries[0].Environment)!;
            s.Save(s.Data.UpsertEnvironment(env.Name, env with { AlwaysAsk = false }).Authorize(request, default));
            _time.Advance(TimeSpan.FromMinutes(1));
            s.Save(s.Data.Revoke(s.Data.Authorizations[0].Id));
        }
        _store.RestoreBackup(_store.ListBackups()[0]);
        using (var s = _store.Unlock(Password)) { Assert.NotEmpty(s.Data.Entries); Assert.Empty(s.Data.Authorizations); }
        using (var s = _store.Unlock(Password))
        {
            Assert.Empty(s.Data.Authorizations);
            s.Save(s.Data.Authorize(Keywarden.Core.Broker.UseRequest.For(s.Data.Entries[0], "/bin/tool", [], "/w", new Dictionary<string, string>()), default));
        }
        using (var s = _store.Unlock(Password)) Assert.Single(s.Data.Authorizations);
    }

    [Fact]
    public void 備份目錄無法列舉時存檔仍算成功()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "以 Windows 權限模擬");
        if (!OperatingSystem.IsWindows()) return;
        using var s = CreateWith("資料庫");
        var folder = new DirectoryInfo(Path.GetDirectoryName(_store.ListBackups()[0].Path)!);
        var rule = new System.Security.AccessControl.FileSystemAccessRule(System.Security.Principal.WindowsIdentity.GetCurrent().User!, System.Security.AccessControl.FileSystemRights.ListDirectory, System.Security.AccessControl.AccessControlType.Deny);
        void Change(Action<System.Security.AccessControl.DirectorySecurity> change) { var acl = folder.GetAccessControl(); change(acl); folder.SetAccessControl(acl); }
        Change(a => a.AddAccessRule(rule));
        try { s.Save(Data("最新")); }
        finally { Change(a => a.RemoveAccessRule(rule)); }
        Assert.Equal("最新", s.Data.Entries[0].Name);
    }

    [Fact]
    public void 在空白目錄從檔案還原後能以原密碼解鎖()
    {
        CreateWith("資料庫").Dispose();
        var copy = _dir["copy.kwv"];
        File.WriteAllBytes(copy, _store.ReadSealed());
        var fresh = new VaultStore(_dir["new/computer"], new(8192, 1), _time);
        fresh.Restore(File.ReadAllBytes(copy));
        using var s = fresh.Unlock(Password);
        Assert.Equal("資料庫", Assert.Single(s.Data.Entries).Name);
        Assert.True(File.Exists(copy));
    }

    [Fact]
    public void 從檔案還原後授權清空()
    {
        var copy = _dir["copy.kwv"];
        using (var s = CreateWith("資料庫"))
        {
            s.Save(s.Data.Authorize(Keywarden.Core.Broker.UseRequest.For(s.Data.Entries[0], "/bin/tool", [], "/w", new Dictionary<string, string>()), default));
            File.WriteAllBytes(copy, _store.ReadSealed());
        }
        _store.Restore(File.ReadAllBytes(copy));
        using (var s = _store.Unlock(Password)) Assert.Empty(s.Data.Authorizations);
    }

    [Fact]
    public void 選到匯出檔或隨便的檔案時拒絕且現有保管檔不變()
    {
        CreateWith("資料庫").Dispose();
        var before = _store.ReadSealed();
        var export = Path.Combine(AppContext.BaseDirectory, "Fixtures", "export-win.kwx");
        foreach (var path in new[] { export, _dir.Write("note.txt", "hello"), _dir.Write("empty.kwv", "") })
            Assert.Throws<SealedFileException>(() => _store.Restore(File.ReadAllBytes(path)));
        Assert.Equal(before, _store.ReadSealed());
        Assert.Empty(Directory.GetFiles(_dir["home"], "vault.damaged-*"));
        Assert.False(File.Exists(_dir["home/restored"]));
    }

    [Fact]
    public void 選到目前的保管檔本身也不遺失資料()
    {
        CreateWith("資料庫").Dispose();
        _store.Restore(File.ReadAllBytes(_store.FilePath));
        Assert.Equal("資料庫", NameAfterUnlock());
    }
}
