using System.Security.Cryptography;
using Keywarden.Core.Vault;

namespace Keywarden.Tests;

public sealed class BackupCopiesTests : IDisposable
{
    static readonly DateTimeOffset Start = new(2026, 12, 30, 9, 0, 0, TimeSpan.Zero);
    readonly TempDir _dir = new();
    readonly string _folder;
    readonly BackupCopies _copies = new("PC1");
    readonly (byte[] Key, KeySlot Slot) _mine = NewKey(), _other = NewKey();

    public BackupCopiesTests() => _folder = Directory.CreateDirectory(_dir["cloud"]).FullName;
    public void Dispose() => _dir.Dispose();

    /// <summary>每把金鑰代表一份保管檔的一個主密碼。</summary>
    static (byte[], KeySlot) NewKey() { var key = RandomNumberGenerator.GetBytes(32); return (key, KeySlot.Create("password", key, new(8, 1))); }
    static byte[] Vault((byte[] Key, KeySlot Slot) k, byte content) => SealedFile.Seal(FileKind.Vault, [content], k.Key, k.Slot);
    static string Id((byte[] Key, KeySlot Slot) k) => SealedFile.KeyId(Vault(k, 0))!;

    void Write((byte[], KeySlot) key, byte content, int minute, params string[] retired) => _copies.Write(_folder, Vault(key, content), Start.AddMinutes(minute), retired);
    void Write(byte content, int minute) => Write(_mine, content, minute);

    /// <summary>用這把金鑰開得了的內容，新到舊。</summary>
    byte[] Contents((byte[] Key, KeySlot Slot) k) =>
        [.. Directory.GetFiles(Path.Combine(_folder, "keywarden-PC1"), "vault-2*.kwv").OrderDescending().Select(File.ReadAllBytes)
            .Where(f => SealedFile.KeyId(f) == Id(k)).Select(f => SealedFile.OpenWithKey(FileKind.Vault, f, k.Key).Plain[0])];

    [Fact]
    public void 寫入電腦名稱子資料夾()
    {
        Write(1, 0);
        Assert.Equal("vault-20261230090000000.kwv", Path.GetFileName(Assert.Single(Directory.GetFiles(Path.Combine(_folder, "keywarden-PC1")))));
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Theory, InlineData("a/b\\c:d", "keywarden-a-b-c-d"), InlineData("..", "keywarden-computer"), InlineData("我的 Mac", "keywarden-我的 Mac")]
    public void 電腦名稱含不合法字元時替換(string machine, string expected)
    {
        new BackupCopies(machine).Write(_folder, Vault(_mine, 1), Start, []);
        Assert.Equal(expected, Path.GetFileName(Assert.Single(Directory.GetDirectories(_folder))));
    }

    [Fact]
    public void 內容相同不重複寫()
    {
        var (one, two) = (Vault(_mine, 1), Vault(_mine, 2));
        var minute = 0;
        foreach (var vault in new[] { one, one, two, one }) _copies.Write(_folder, vault, Start.AddMinutes(minute++), []);
        Assert.Equal([1, 2, 1], Contents(_mine));
    }

    [Fact]
    public void 只留五份且不碰別人的檔案()
    {
        string[] others = ["cloud/keywarden-PC1/筆記.txt", "cloud/keywarden-PC1/vault-abc.kwv", "cloud/keywarden-PC1/vault-20200101000000000.kwv", "cloud/keywarden-PC2/vault-20200101000000000.kwv", "cloud/vault-20200101000000000.kwv"];
        foreach (var other in others) _dir.Write(other, "x");
        for (byte i = 1; i <= 7; i++) Write(i, i);
        Assert.All(others, o => Assert.True(File.Exists(_dir[o])));
        Assert.Equal([7, 6, 5, 4, 3], Contents(_mine));
    }

    [Fact]
    public void 同名電腦的另一份保管檔不會被清掉()
    {
        for (byte i = 1; i <= 3; i++) Write(_other, i, i);
        for (byte i = 1; i <= 7; i++) Write(i, i); // 時間也相同
        Write(_mine, 8, 9, "其他停用過的");
        Assert.Equal([3, 2, 1], Contents(_other));
        Assert.Equal([8, 7, 6, 5, 4], Contents(_mine));
    }

    [Fact]
    public void 變更主密碼後刪除舊密碼的檔案()
    {
        Write(_other, 1, 0);
        Write(_other, 2, 1);
        Write(_mine, 3, 5, Id(_other));
        Assert.Empty(Contents(_other));
        Assert.Equal([3], Contents(_mine));
    }

    [Fact]
    public void 時鐘倒退後變更主密碼仍刪除舊密碼的檔案()
    {
        for (byte i = 1; i <= 5; i++) Write(_other, i, i);
        Write(_mine, 9, -60, Id(_other));
        Assert.Empty(Contents(_other));
        Assert.Equal([9], Contents(_mine));
    }

    [Fact]
    public void 還原成舊密碼的內容時兩邊都保留()
    {
        Write(_other, 1, 0, Id(_mine));
        Write(_mine, 2, 1, Id(_mine)); // 目前用的就是停用過的那一把
        Assert.Equal([1], Contents(_other));
        Assert.Equal([2], Contents(_mine));
    }

    [Fact]
    public void 時鐘倒退時新的一份仍是最新()
    {
        for (byte i = 1; i <= 5; i++) Write(i, i);
        Write(9, -60);
        Assert.Equal([9, 5, 4, 3, 2], Contents(_mine));
    }

    [Fact]
    public void 寫入失敗時不刪舊檔()
    {
        for (byte i = 1; i <= 5; i++) Write(i, i);
        var newest = Directory.GetFiles(Path.Combine(_folder, "keywarden-PC1")).Max()!;
        using (new FileStream(newest, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.ThrowsAny<IOException>(() => Write(9, 9));
        Assert.Equal([5, 4, 3, 2, 1], Contents(_mine));
    }

    [Fact]
    public void 資料夾不存在時丟錯且不建立()
    {
        Assert.Throws<DirectoryNotFoundException>(() => _copies.Write(_dir["offline"], Vault(_mine, 1), Start, []));
        Assert.False(Directory.Exists(_dir["offline"]));
    }

    [Fact]
    public void 保管檔損壞時不寫入也不清理()
    {
        Write(1, 0);
        for (var i = 1; i <= 6; i++) _dir.Write($"cloud/keywarden-PC1/vault-2020010100000000{i}.kwv", "x");
        Assert.Throws<SealedFileException>(() => _copies.Write(_folder, [1], Start.AddMinutes(1), []));
        Assert.Equal(7, Directory.GetFiles(Path.Combine(_folder, "keywarden-PC1")).Length);
    }
}
