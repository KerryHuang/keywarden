using Keywarden.Core.Vault;

namespace Keywarden.Tests;

public sealed class BackupCopiesTests : IDisposable
{
    static readonly DateTimeOffset Start = new(2026, 12, 30, 9, 0, 0, TimeSpan.Zero);
    readonly TempDir _dir = new();
    readonly string _folder;
    readonly BackupCopies _copies = new("PC1");

    public BackupCopiesTests() => _folder = Directory.CreateDirectory(_dir["cloud"]).FullName;
    public void Dispose() => _dir.Dispose();

    void Write(byte content, int minute, DateTimeOffset? changed = null) => _copies.Write(_folder, [content], Start.AddMinutes(minute), changed);
    /// <summary>新到舊的內容。</summary>
    byte[] Contents(string sub = "keywarden-PC1") => [.. Directory.GetFiles(Path.Combine(_folder, sub), "vault-*.kwv").OrderDescending().Select(f => File.ReadAllBytes(f)[0])];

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
        new BackupCopies(machine).Write(_folder, [1], Start, null);
        Assert.Equal(expected, Path.GetFileName(Assert.Single(Directory.GetDirectories(_folder))));
    }

    [Fact]
    public void 內容相同不重複寫()
    {
        Write(1, 0);
        Write(1, 1);
        Assert.Equal([1], Contents());
        Write(2, 2);
        Write(1, 3);
        Assert.Equal([1, 2, 1], Contents());
    }

    [Fact]
    public void 只留五份且不碰別人的檔案()
    {
        string[] others = ["cloud/keywarden-PC1/筆記.txt", "cloud/keywarden-PC1/vault-abc.kwv", "cloud/keywarden-PC2/vault-20200101000000000.kwv", "cloud/vault-20200101000000000.kwv"];
        foreach (var other in others) _dir.Write(other, "x");
        for (byte i = 1; i <= 7; i++) Write(i, i);
        Assert.All(others, o => Assert.True(File.Exists(_dir[o])));
        Assert.Equal([7, 6, 5, 4, 3], Contents().Where(c => c != (byte)'x'));
    }

    [Fact]
    public void 變更主密碼後刪除較舊的檔案()
    {
        Write(1, 0);
        Write(2, 1);
        Write(3, 5, Start.AddMinutes(3));
        Assert.Equal([3], Contents());
    }

    [Fact]
    public void 內容沒變也會補刪變更前的檔案()
    {
        Write(1, 0);
        Write(2, 5);
        Write(2, 6, Start.AddMinutes(3));
        Assert.Equal([2], Contents());
    }

    [Fact]
    public void 時鐘倒退時新的一份仍是最新()
    {
        for (byte i = 1; i <= 5; i++) Write(i, i);
        Write(9, -60, Start.AddMinutes(-30));
        Assert.Equal([9, 5, 4, 3, 2], Contents());
    }

    [Fact]
    public void 寫入失敗時不刪舊檔()
    {
        for (byte i = 1; i <= 5; i++) Write(i, i);
        var newest = Directory.GetFiles(Path.Combine(_folder, "keywarden-PC1")).Max()!;
        using (new FileStream(newest, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.ThrowsAny<IOException>(() => Write(9, 9, Start.AddMinutes(8)));
        Assert.Equal([5, 4, 3, 2, 1], Contents());
    }

    [Fact]
    public void 資料夾不存在時丟錯且不建立()
    {
        Assert.Throws<DirectoryNotFoundException>(() => _copies.Write(_dir["offline"], [1], Start, null));
        Assert.False(Directory.Exists(_dir["offline"]));
    }
}
