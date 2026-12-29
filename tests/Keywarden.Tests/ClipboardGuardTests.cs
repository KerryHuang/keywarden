using Keywarden.App;
using Microsoft.Extensions.Time.Testing;

namespace Keywarden.Tests;

public sealed class ClipboardGuardTests
{
    /// <summary>單格剪貼簿；可指定接下來幾次寫入被其他程式占用。</summary>
    sealed class FakeClipboard : IClipboardAccess
    {
        public string? Text;
        public bool Secret;
        public int Busy, UnreadableTimes;
        void Try() { if (Busy > 0) { Busy--; throw new InvalidOperationException("busy"); } }
        public Task SetAsync(string text, bool secret) { Try(); (Text, Secret) = (text, secret); return Task.CompletedTask; }
        public Task<string?> GetTextAsync() => UnreadableTimes-- > 0 ? throw new InvalidOperationException("busy") : Task.FromResult(Text);
        public Task ClearAsync() { Try(); Text = null; return Task.CompletedTask; }
    }

    readonly FakeTimeProvider _time = new() { AutoAdvanceAmount = TimeSpan.Zero };
    readonly FakeClipboard _clip = new();
    readonly ClipboardGuard _guard;
    public ClipboardGuardTests() => _guard = new(_clip, _time);

    [Fact]
    public async Task 密碼30秒後清空()
    {
        await _guard.CopySecretAsync("p1");
        Assert.Equal(("p1", true), (_clip.Text, _clip.Secret));
        _time.Advance(TimeSpan.FromSeconds(29));
        Assert.Equal("p1", _clip.Text);
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(_clip.Text);
    }

    [Fact]
    public async Task 內容已換成別的就不清()
    {
        await _guard.CopySecretAsync("p1");
        _clip.Text = "使用者自己複製的";
        _time.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal("使用者自己複製的", _clip.Text);
    }

    [Fact]
    public async Task 連續複製時以最後一次重新計時()
    {
        await _guard.CopySecretAsync("p1");
        _time.Advance(TimeSpan.FromSeconds(20));
        await _guard.CopySecretAsync("p2");
        _time.Advance(TimeSpan.FromSeconds(20));
        Assert.Equal("p2", _clip.Text);
        _time.Advance(TimeSpan.FromSeconds(10));
        Assert.Null(_clip.Text);
    }

    [Fact]
    public async Task 主機與帳號不會清空()
    {
        await _guard.CopySecretAsync("same");
        await _guard.CopyPlainAsync("same");
        _time.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(("same", false), (_clip.Text, _clip.Secret));
    }

    [Fact]
    public async Task 結束程式時清空()
    {
        await _guard.CopySecretAsync("p1");
        await _guard.ClearIfOwnedAsync();
        Assert.Null(_clip.Text);
    }

    [Theory, InlineData(2, true), InlineData(3, false)]
    public async Task 剪貼簿被占用時最多試3次(int busy, bool success)
    {
        _clip.Busy = busy;
        var copy = _guard.CopySecretAsync("p1");
        for (var i = 0; i < 3 && !copy.IsCompleted; i++) { _time.Advance(TimeSpan.FromMilliseconds(100)); await Task.Delay(20, TestContext.Current.CancellationToken); }
        if (success) { await copy; Assert.Equal("p1", _clip.Text); }
        else Assert.Contains("剪貼簿", (await Assert.ThrowsAsync<ClipboardBusyException>(() => copy)).Message);
    }

    [Fact]
    public async Task 前一筆晚到的清除不影響新複製的內容()
    {
        var queue = new List<Func<Task>>();
        var guard = new ClipboardGuard(_clip, _time, queue.Add);
        await guard.CopySecretAsync("p1");
        _time.Advance(TimeSpan.FromSeconds(30));
        await guard.CopySecretAsync("p2");
        await Assert.Single(queue)();
        Assert.Equal("p2", _clip.Text);
    }

    [Fact]
    public async Task 清除失敗會持續重試()
    {
        await _guard.CopySecretAsync("p1");
        _clip.UnreadableTimes = 4;
        _time.Advance(TimeSpan.FromSeconds(30));
        for (var i = 0; i < 20 && _clip.Text is not null; i++) { _time.Advance(TimeSpan.FromSeconds(1)); await Task.Delay(10, TestContext.Current.CancellationToken); }
        Assert.Null(_clip.Text);
    }
}
