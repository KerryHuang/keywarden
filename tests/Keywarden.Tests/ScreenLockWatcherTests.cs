using Keywarden.App;

namespace Keywarden.Tests;

public sealed class ScreenLockWatcherTests
{
    // 系統運作時間不含睡眠；時鐘走得比它多就表示睡過。程式忙碌而延遲檢查時兩者一起增加，不算睡眠
    [Theory, InlineData(1, 1, false, false), InlineData(40, 40, false, false), InlineData(10, 1, false, true), InlineData(1, 1, true, true)]
    public void 螢幕鎖定或睡眠過就要上鎖(int wallSeconds, int awakeSeconds, bool locked, bool expected) =>
        Assert.Equal(expected, ScreenLockWatcher.ShouldLock(TimeSpan.FromSeconds(wallSeconds), TimeSpan.FromSeconds(awakeSeconds), locked));

    [Fact]
    public void 能讀取本機目前的狀態而不出錯()
    {
        using var watcher = new ScreenLockWatcher(() => { });
        _ = ScreenLockWatcher.IsLocked();
    }
}
