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
        // 沒設定 Hello 的 Windows 也會查得出金鑰不存在
        if (_key.Status() == UserKeyStatus.Available) Assert.Equal(UserKeyError.Lost, error);
        else Assert.True(error is UserKeyError.Lost or UserKeyError.Unavailable, $"{error}");
    }

    /// <summary>格式正確、但不是這台電腦的金鑰。</summary>
    [Fact]
    public void Mac的金鑰內容不對時回報失效()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS() && _key.Status() == UserKeyStatus.Available, "需要 Touch ID 函式庫");
        var state = new byte[4 + 427 + 65];
        Random.Shared.NextBytes(state);
        BitConverter.TryWriteBytes(state, 427);
        using var peer = System.Security.Cryptography.ECDiffieHellman.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        var q = peer.ExportParameters(false).Q;
        byte[] point = [4, .. q.X!, .. q.Y!];
        point.CopyTo(state, 4 + 427);
        Assert.Equal(UserKeyError.Lost, Assert.Throws<UserKeyException>(() => _key.Derive(state, "測試", Ct)).Error);
    }

    [Theory, InlineData(0), InlineData(31), InlineData(100)]
    public void 內容長度不對時回報失效(int length)
    {
        Assert.SkipUnless(_key.Status() == UserKeyStatus.Available, "這台電腦不能驗證");
        Assert.Equal(UserKeyError.Lost, Assert.Throws<UserKeyException>(() => _key.Derive(new byte[length], "測試", Ct)).Error);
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
