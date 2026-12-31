using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Keywarden.Core.Update;

namespace Keywarden.Tests;

/// <summary>假的 GitHub：一個最新發布與一個安裝檔。</summary>
sealed class FakeGitHub : HttpMessageHandler
{
    public const string Suffix = "-win-x64-setup.exe", Downloads = "https://github.com/KerryHuang/keywarden/releases/download/";
    public byte[] Installer = "installer"u8.ToArray();
    public string Tag = "v0.3.0", Name = "keywarden-0.3.0" + Suffix;
    public string? Digest, Url, Feed;
    public bool Draft, Prerelease, Offline, NoAsset, NoLength;
    /// <summary>送出一半後等它完成才繼續；失敗就中斷連線。</summary>
    public Task? Half;
    public readonly List<HttpRequestMessage> Requests = [];
    public int DownloadCount => Requests.Count(r => r.RequestUri!.Host == "github.com");

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        lock (Requests) Requests.Add(request);
        if (Offline) throw new HttpRequestException("offline");
        if (request.RequestUri!.Host != "api.github.com") 
        {
            var content = new StreamContent(new Body(Installer, Half ?? Task.CompletedTask));
            if (!NoLength) content.Headers.ContentLength = Installer.Length;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
        object[] assets = NoAsset ? [] : [new { name = "keywarden-0.3.0-macos-arm64.dmg", browser_download_url = Downloads + "x.dmg", digest = "sha256:" + new string('0', 64) },
            new { name = Name, browser_download_url = Url ?? Downloads + Tag + "/" + Name, digest = Digest ?? "sha256:" + Convert.ToHexString(SHA256.HashData(Installer)) }];
        var json = Feed ?? JsonSerializer.Serialize(new { tag_name = Tag, draft = Draft, prerelease = Prerelease, assets });
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
    }

    sealed class Body(byte[] data, Task half) : Stream
    {
        int _at;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel = default)
        {
            var middle = data.Length / 2;
            if (_at == middle) await half.WaitAsync(cancel);
            var n = Math.Min(buffer.Length, (_at < middle ? middle : data.Length) - _at);
            data.AsMemory(_at, n).CopyTo(buffer);
            _at += n;
            return n;
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancel) => ReadAsync(buffer.AsMemory(offset, count), cancel).AsTask();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

public sealed class UpdaterTests : IDisposable
{
    static CancellationToken Ct => TestContext.Current.CancellationToken;
    readonly TempDir _dir = new();
    readonly FakeGitHub _hub = new();
    public void Dispose() { _hub.Dispose(); _dir.Dispose(); }

    string Folder => _dir["updates"];
    Updater New(string current = "0.2.0") => new(new(_hub, false), Folder, new(current), FakeGitHub.Suffix);
    string[] Files => Directory.Exists(Folder) ? [.. Directory.GetFiles(Folder).Select(f => Path.GetFileName(f)!)] : [];

    [Theory, InlineData("0.2.0", true), InlineData("0.2.9.0", true), InlineData("0.3.0", false), InlineData("0.3.0.0", false), InlineData("0.10.0", false)]
    public async Task 較新版本才下載(string current, bool newer)
    {
        var result = await New(current).CheckAsync(Ct);
        if (!newer) { Assert.IsType<UpToDate>(result); Assert.Equal(0, _hub.DownloadCount); return; }
        var ready = Assert.IsType<Ready>(result);
        Assert.Equal(new Version(0, 3, 0), ready.Version);
        Assert.Equal(_hub.Installer, File.ReadAllBytes(ready.Path));
        Assert.Equal([_hub.Name], Files);
    }

    sealed class Log : IProgress<DownloadProgress>
    {
        public readonly List<DownloadProgress> Items = [];
        public void Report(DownloadProgress value) => Items.Add(value);
    }

    [Fact]
    public async Task 有大小時回報到百分之百且不過度頻繁()
    {
        _hub.Installer = new byte[20_000_000];
        var log = new Log();
        Assert.IsType<Ready>(await New().CheckAsync(Ct, log));
        Assert.Equal(new(0, 20_000_000), log.Items[0]);
        Assert.Equal(new(20_000_000, 20_000_000), log.Items[^1]);
        Assert.InRange(log.Items.Count, 50, 101);
        Assert.Equal(log.Items.Select(p => p.Received).Order(), log.Items.Select(p => p.Received));
    }

    [Fact]
    public async Task 沒有大小時只回報已下載量()
    {
        (_hub.Installer, _hub.NoLength) = (new byte[3 << 20], true);
        var log = new Log();
        Assert.IsType<Ready>(await New().CheckAsync(Ct, log));
        Assert.All(log.Items, p => Assert.Null(p.Total));
        Assert.Equal((4, 3L << 20), (log.Items.Count, log.Items[^1].Received));
    }

    [Fact]
    public async Task 已下載過時不回報進度()
    {
        await New().CheckAsync(Ct);
        var log = new Log();
        Assert.IsType<Ready>(await New().CheckAsync(Ct, log));
        Assert.Empty(log.Items);
    }

    [Fact]
    public async Task 下載中斷時說明連線問題()
    {
        _hub.Half = Task.FromException(new IOException("reset"));
        Assert.Contains("無法連線到 GitHub", Assert.IsType<CheckFailed>(await New().CheckAsync(Ct)).Reason);
    }

    [Theory, InlineData(true, false), InlineData(false, true)]
    public async Task 草稿與預覽版忽略(bool draft, bool prerelease)
    {
        (_hub.Draft, _hub.Prerelease) = (draft, prerelease);
        Assert.IsType<UpToDate>(await New().CheckAsync(Ct));
    }

    [Fact]
    public async Task 雜湊不符時刪除檔案且不提示()
    {
        _hub.Digest = "sha256:" + new string('a', 64);
        Assert.IsType<CheckFailed>(await New().CheckAsync(Ct));
        Assert.Empty(Files);
    }

    [Theory, InlineData(""), InlineData("md5:abc"), InlineData("sha256:abc")]
    public async Task 雜湊缺少或格式不對時不下載(string digest)
    {
        _hub.Digest = digest;
        Assert.IsType<CheckFailed>(await New().CheckAsync(Ct));
        Assert.Equal(0, _hub.DownloadCount);
    }

    [Theory, InlineData("https://evil.example/keywarden.exe"), InlineData("http://github.com/KerryHuang/keywarden/releases/download/x"),
     InlineData("https://github.com/KerryHuang/keywarden-evil/releases/download/x"), InlineData("https://github.com/KerryHuang/keywarden/releases/download/../../../evil/x")]
    public async Task 下載網址不屬於本repo時拒絕(string url)
    {
        _hub.Url = url;
        Assert.IsType<CheckFailed>(await New().CheckAsync(Ct));
        Assert.Single(_hub.Requests);
    }

    [Theory, InlineData("../evil"), InlineData("a\\b"), InlineData("C:evil"), InlineData("")]
    public async Task 檔名含路徑時拒絕(string name)
    {
        (_hub.Name, _hub.Url) = (name + FakeGitHub.Suffix, FakeGitHub.Downloads + "x");
        Assert.IsType<CheckFailed>(await New().CheckAsync(Ct));
        Assert.Equal(0, _hub.DownloadCount);
    }

    [Theory, InlineData("not json"), InlineData("[]"), InlineData("{}"), InlineData("""{"draft":false,"prerelease":false,"tag_name":"abc","assets":[]}""")]
    public async Task 回應看不懂時回報失敗(string feed)
    {
        _hub.Feed = feed;
        Assert.IsType<CheckFailed>(await New().CheckAsync(Ct));
    }

    [Fact]
    public async Task 安裝檔還沒上傳完不說成已是最新版()
    {
        _hub.NoAsset = true;
        Assert.IsType<CheckFailed>(await New().CheckAsync(Ct));
    }

    [Fact]
    public async Task 連線失敗回報失敗()
    {
        _hub.Offline = true;
        Assert.NotEmpty(Assert.IsType<CheckFailed>(await New().CheckAsync(Ct)).Reason);
    }

    [Fact]
    public async Task 已下載過不重抓()
    {
        Assert.IsType<Ready>(await New().CheckAsync(Ct));
        Assert.IsType<Ready>(await New().CheckAsync(Ct));
        Assert.Equal(1, _hub.DownloadCount);
        File.WriteAllText(Path.Combine(Folder, _hub.Name), "half");
        Assert.IsType<Ready>(await New().CheckAsync(Ct));
        Assert.Equal(2, _hub.DownloadCount);
    }

    [Fact]
    public async Task 舊的下載檔會清掉且不碰別的檔案()
    {
        _dir.Write("updates/keywarden-0.2.5-win-x64-setup.exe", "old");
        _dir.Write("updates/keywarden-0.3.0-win-x64-setup.exe.part", "half");
        _dir.Write("updates/note.txt", "x");
        await New().CheckAsync(Ct);
        Assert.Equal([_hub.Name, "note.txt"], Files.Order());
        await New("0.3.0").CheckAsync(Ct);
        Assert.Equal(["note.txt"], Files);
    }

    [Fact]
    public async Task 安裝前檔案被換掉驗證失敗()
    {
        var updater = New();
        var ready = Assert.IsType<Ready>(await updater.CheckAsync(Ct));
        Assert.True(await updater.VerifyAsync(ready));
        File.WriteAllText(ready.Path, "evil");
        Assert.False(await updater.VerifyAsync(ready));
        File.Delete(ready.Path);
        Assert.False(await updater.VerifyAsync(ready));
    }

    [Fact]
    public async Task 要求不帶使用者資料()
    {
        await New().CheckAsync(Ct);
        Assert.Equal(2, _hub.Requests.Count);
        Assert.All(_hub.Requests, r => { Assert.Equal("keywarden", r.Headers.UserAgent.ToString()); Assert.Single(r.Headers); Assert.Null(r.Content); });
    }
}
