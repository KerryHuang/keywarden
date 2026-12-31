using Keywarden.Core.Keys;

namespace Keywarden.Tests;

/// <summary>直接呼叫本機的硬體金鑰，只測不會跳出驗證的部分；其餘要實機操作。名稱為測試專用。</summary>
public sealed class UserKeyTests : IDisposable
{
    readonly IUserKey _key = UserKeys.ForCurrentPlatform($"keywarden-test-{Guid.NewGuid():N}");
    static CancellationToken Ct => TestContext.Current.CancellationToken;
    public void Dispose() => _key.Delete();

    [Fact]
    public void 狀態查詢不拋錯且平台名稱固定()
    {
        Assert.True(Enum.IsDefined(_key.Status()));
        // 寫在檔案裡，改了會讓使用者已設定的解鎖失效
        Assert.Equal(OperatingSystem.IsMacOS() ? "macos" : "windows", _key.Platform);
    }

    [Fact]
    public void 金鑰不存在時回報失效()
    {
        var error = Assert.Throws<UserKeyException>(() => _key.Derive(new byte[32], "測試", Ct)).Error;
        Assert.Equal(_key.Status() == UserKeyStatus.Available ? UserKeyError.Lost : UserKeyError.Unavailable, error);
    }

    [Fact]
    public void 重複刪除不拋錯()
    {
        _key.Delete();
        _key.Delete();
    }

    [Fact]
    public void 已取消時立即回報()
    {
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        Assert.Equal(UserKeyError.Canceled, Assert.Throws<UserKeyException>(() => _key.Create("測試", canceled.Token)).Error);
        Assert.Equal(UserKeyError.Canceled, Assert.Throws<UserKeyException>(() => _key.Derive(new byte[32], "測試", canceled.Token)).Error);
    }
}
