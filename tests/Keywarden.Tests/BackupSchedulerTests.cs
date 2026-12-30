using Avalonia.Headless.XUnit;
using Keywarden.App;
using Keywarden.Core.Vault;

namespace Keywarden.Tests;

public sealed class BackupSchedulerTests : IDisposable
{
    const string Password = VaultFixture.Password, Next = "second password 2";
    readonly VaultFixture _f = new();
    readonly ManualResetEventSlim _release = new();
    readonly BackupCopies _copies = new("PC1");
    string? _stuck;
    int _writes, _finished;
    BackupScheduler _s = null!;

    public void Dispose()
    {
        _release.Set();
        _s?.Dispose();
        SpinWait.SpinUntil(() => _finished == _writes, TimeSpan.FromSeconds(5)); // 放行的寫入結束後才能刪暫存目錄
        _f.Dispose();
    }

    string Folder(string name) => Directory.CreateDirectory(_f.Dir[name]).FullName;
    string[] Files(string folder) => Directory.Exists(Path.Combine(folder, "keywarden-PC1")) ? [.. Directory.GetFiles(Path.Combine(folder, "keywarden-PC1"), "*.kwv").OrderDescending()] : [];
    bool UpToDate(string folder) => Files(folder) is [var newest, ..] && File.ReadAllBytes(newest).AsSpan().SequenceEqual(_f.Store.ReadSealed());
    BackupStatus Status(string folder) => _s.Status.Single(s => s.Folder == folder);

    async Task Unlocked(params string[] folders)
    {
        _f.CreateFile(_f.Entry());
        _f.Settings.Save(_f.Settings.Current with { BackupFolders = folders });
        _s = new(_f.Vault, (folder, content, readAt, retired) =>
        {
            Interlocked.Increment(ref _writes);
            if (folder == _stuck) _release.Wait();
            try { _copies.Write(folder, content, readAt, retired); } finally { Interlocked.Increment(ref _finished); }
        }, _f.Dir["home"], _f.Time);
        await _f.Vault.UnlockAsync(Password);
    }

    void SaveEntry(string name) { _f.Time.Advance(TimeSpan.FromSeconds(1)); _f.Vault.Save(_f.Vault.Data!.Upsert(_f.Entry(name))); }

    [AvaloniaFact]
    public async Task 存檔後每個位置都有最新檔案()
    {
        var (a, b) = (Folder("a"), Folder("b"));
        await Unlocked(a, b);
        await Ui.Until(() => UpToDate(a) && UpToDate(b));
        SaveEntry("NP");
        await Ui.Until(() => UpToDate(a) && UpToDate(b));
        Assert.Equal(2, Files(a).Length);
    }

    [AvaloniaFact]
    public async Task 一個位置失敗不影響其他位置()
    {
        var (bad, good) = (_f.Dir["offline"], Folder("b"));
        await Unlocked(bad, good);
        await Ui.Until(() => Status(bad).Error is not null && Status(good).LastSuccess is not null);
        Assert.Contains("找不到資料夾", Status(bad).Error);
        Assert.Null(Status(good).Error);
        Assert.True(UpToDate(good));
    }

    [AvaloniaFact]
    public async Task 沒設定位置時不讀檔也不提醒()
    {
        await Unlocked();
        using (new FileStream(_f.Store.FilePath, FileMode.Open, FileAccess.Read, FileShare.None)) _s.Request();
        _f.Time.Advance(TimeSpan.FromHours(2));
        Assert.Empty(_s.Status);
        Assert.Equal(0, _writes);
    }

    [AvaloniaFact]
    public async Task 位置卡住時存檔上鎖與結束都不等待()
    {
        var (stuck, good) = (Folder("a"), Folder("b"));
        _stuck = stuck;
        await Unlocked(stuck, good);
        await Ui.Until(() => _writes == 2);
        SaveEntry("NP");
        await Ui.Until(() => UpToDate(good));
        _f.Vault.Lock();
        Assert.Equal(VaultState.Locked, _f.Vault.State);
        Assert.Null(Status(stuck).LastSuccess);
        _s.Dispose();
        Assert.Empty(Files(stuck));
    }

    [AvaloniaFact]
    public async Task 長時間沒有回應的位置會顯示失敗且不重疊執行()
    {
        var stuck = _stuck = Folder("a");
        await Unlocked(stuck);
        await Ui.Until(() => _writes == 1);
        _f.Time.Advance(TimeSpan.FromHours(1));
        Assert.NotNull(Status(stuck).Error);
        Assert.Equal(1, _writes);
        _release.Set();
        await Ui.Until(() => Status(stuck).Error is null && UpToDate(stuck));
    }

    [AvaloniaFact]
    public async Task 連續存檔只補最後一次()
    {
        var a = _stuck = Folder("a");
        await Unlocked(a);
        await Ui.Until(() => _writes == 1);
        for (var i = 0; i < 5; i++) SaveEntry($"n{i}");
        _release.Set();
        await Ui.Until(() => UpToDate(a));
        Assert.Equal(2, _writes);
    }

    [AvaloniaFact]
    public async Task 失敗後一小時重試成功()
    {
        var a = _f.Dir["offline"];
        await Unlocked(a);
        await Ui.Until(() => Status(a).Error is not null);
        Folder("offline");
        _f.Vault.Lock();
        _f.Time.Advance(TimeSpan.FromHours(1));
        await Ui.Until(() => Status(a).Error is null && UpToDate(a));
    }

    [AvaloniaFact]
    public async Task 離線時變更主密碼恢復後舊檔被刪()
    {
        var a = Folder("a");
        await Unlocked(a);
        await Ui.Until(() => UpToDate(a));
        SaveEntry("NP");
        await Ui.Until(() => UpToDate(a) && Status(a).LastSuccess == _f.Time.GetUtcNow());
        Directory.Move(a, a + "-away");
        _f.Time.Advance(TimeSpan.FromMinutes(1));
        Assert.Null(await _f.Vault.ChangePasswordAsync(Password, Next));
        await Ui.Until(() => Status(a).Error is not null);
        Assert.Equal(2, Files(a + "-away").Length);
        Directory.Move(a + "-away", a);
        _f.Time.Advance(TimeSpan.FromHours(1));
        await Ui.Until(() => Status(a).Error is null);
        SealedFile.OpenWithPassword(FileKind.Vault, File.ReadAllBytes(Assert.Single(Files(a))), Next);
    }

    [AvaloniaFact]
    public async Task 加入時立即備份並顯示結果()
    {
        await Unlocked();
        var a = Folder("a");
        _s.Add(a + Path.DirectorySeparatorChar);
        await Ui.Until(() => Status(a).LastSuccess is not null);
        Assert.True(UpToDate(a));
        Assert.Equal(_f.Time.GetUtcNow(), Status(a).LastSuccess);
        Assert.Equal([a], new Core.SettingsStore(_f.Dir["home/settings.json"]).Current.BackupFolders);
    }

    [AvaloniaFact]
    public async Task 拒絕重複與資料目錄()
    {
        var a = Folder("a");
        await Unlocked(a);
        Assert.Throws<VaultRuleException>(() => _s.Add(a));
        if (OperatingSystem.IsWindows()) Assert.Throws<VaultRuleException>(() => _s.Add(a.ToUpperInvariant()));
        Assert.Throws<VaultRuleException>(() => _s.Add(_f.Dir["home"]));
        Assert.Throws<VaultRuleException>(() => _s.Add(Folder("home/backups")));
        Assert.Equal(a, Assert.Single(_s.Status).Folder);
        _s.Add(Folder("home-2"));
    }

    [AvaloniaFact]
    public async Task 移除位置不刪檔案()
    {
        var a = Folder("a");
        await Unlocked(a);
        await Ui.Until(() => UpToDate(a) && Status(a).LastSuccess is not null);
        _s.Remove(a);
        Assert.Empty(_s.Status);
        Assert.Empty(_f.Settings.Current.BackupFolders);
        Assert.Single(Files(a));
        SaveEntry("NP");
        Assert.Equal(1, _writes);
    }

    [AvaloniaFact]
    public async Task 設定檔寫不進去時提示舊備份可能還在()
    {
        await Unlocked();
        File.Delete(_f.Dir["home/settings.json"]);
        Directory.CreateDirectory(_f.Dir["home/settings.json"]);
        Assert.Contains("仍可用舊密碼開啟", await _f.Vault.ChangePasswordAsync(Password, Next));
        Assert.True(await _f.Vault.VerifyPasswordAsync(Next));
    }

    [AvaloniaFact]
    public async Task 卡住時移除再加入不會留下舊密碼的檔案()
    {
        var a = _stuck = Folder("a");
        await Unlocked(a);
        await Ui.Until(() => _writes == 1); // 手上是舊密碼的內容
        _s.Remove(a);
        Assert.Null(await _f.Vault.ChangePasswordAsync(Password, Next));
        _s.Add(a);
        Assert.Null(Assert.Single(_s.Status).LastSuccess);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal(1, _writes); // 同一個位置不同時寫
        _release.Set();
        await Ui.Until(() => _finished == 2 && Status(a).LastSuccess is not null);
        SealedFile.OpenWithPassword(FileKind.Vault, File.ReadAllBytes(Assert.Single(Files(a))), Next);
    }

    [AvaloniaFact]
    public async Task 卡住時移除後不再寫入()
    {
        var a = _stuck = Folder("a");
        await Unlocked(a);
        await Ui.Until(() => _writes == 1);
        SaveEntry("NP");
        _s.Remove(a);
        Assert.Empty(_s.Status);
        _release.Set();
        await Ui.Until(() => _finished == 1);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal(1, _writes);
    }

    [AvaloniaFact]
    public async Task 變更主密碼途中結束程式下次啟動仍會刪舊檔()
    {
        var a = Folder("a");
        await Unlocked(a);
        await Ui.Until(() => Status(a).LastSuccess is not null);
        _s.Dispose(); // 結束時來不及清理
        _f.Time.Advance(TimeSpan.FromMinutes(1));
        await _f.Vault.ChangePasswordAsync(Password, Next);
        _f.Vault.Lock();
        _s = new(_f.Vault, _copies.Write, _f.Dir["home"], _f.Time);
        await _f.Vault.UnlockAsync(Next);
        await Ui.Until(() => Status(a).LastSuccess is not null);
        SealedFile.OpenWithPassword(FileKind.Vault, File.ReadAllBytes(Assert.Single(Files(a))), Next);
    }
}
