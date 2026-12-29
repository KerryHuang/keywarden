using Keywarden.Core.Keys;

namespace Keywarden.Tests;

/// <summary>直接使用本機真實的系統金鑰中心，名稱為測試專用且結束時刪除。</summary>
public sealed class KeyStoreTests : IDisposable
{
    readonly string _service = $"keywarden-test-{Guid.NewGuid():N}";
    IKeyStore Store => KeyStores.ForCurrentPlatform(_service);

    public void Dispose() { try { Store.Delete(); } catch (NotImplementedException) { } }

    [Fact]
    public void 存取刪除往返()
    {
        byte[] key = [0, 1, 2, 255, 0, 7];
        Store.Save(key);
        Assert.Equal(key, Store.Load());
        Store.Delete();
        Assert.Null(Store.Load());
    }

    [Fact]
    public void 覆寫既有金鑰()
    {
        Store.Save([1, 2, 3]);
        Store.Save([9]);
        Assert.Equal([9], Store.Load());
    }

    [Fact]
    public void 不存在時回傳Null() => Assert.Null(Store.Load());

    [Fact]
    public void 重複刪除不拋錯()
    {
        Store.Save([1]);
        Store.Delete();
        Store.Delete();
    }
}
