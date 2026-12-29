using Keywarden.App;

namespace Keywarden.Tests;

public sealed class ScreenLockWatcherTests
{
    [Theory, InlineData(5, false, false), InlineData(30, false, false), InlineData(31, false, true), InlineData(5, true, true)]
    public void 螢幕鎖定或檢查間隔過長時要上鎖(int seconds, bool locked, bool expected) =>
        Assert.Equal(expected, ScreenLockWatcher.ShouldLock(TimeSpan.FromSeconds(seconds), locked));

    [Fact]
    public void 能讀取本機目前的狀態而不出錯()
    {
        using var watcher = new ScreenLockWatcher(() => { });
    }
}
