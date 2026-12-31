using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Keywarden.Core.Keys;

namespace Keywarden.Tests;

/// <summary>
/// 直接使用本機真實的系統金鑰中心，名稱為測試專用且結束時刪除。
/// 程式只讀取與刪除 0.4.0 留下的項目，所以在這裡建立。Mac 要由同一個程式建立，否則讀取時系統會跳出密碼視窗。
/// </summary>
public sealed class KeyStoreTests : IDisposable
{
    readonly string _service = $"keywarden-test-{Guid.NewGuid():N}";
    IKeyStore Store => KeyStores.ForCurrentPlatform(_service);

    public void Dispose() => Store.Delete();

    byte[] Add(string value)
    {
        if (OperatingSystem.IsMacOS())
        {
            byte[] service = Encoding.UTF8.GetBytes(_service), account = "keywarden"u8.ToArray(), secret = Encoding.UTF8.GetBytes(value);
            Assert.Equal(0, SecKeychainAddGenericPassword(0, (uint)service.Length, service, (uint)account.Length, account, (uint)secret.Length, secret, 0));
            return secret;
        }
        using var p = Process.Start(new ProcessStartInfo("cmdkey", [$"/generic:{_service}", "/user:keywarden", $"/pass:{value}"]) { CreateNoWindow = true, RedirectStandardOutput = true })!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
        return Encoding.Unicode.GetBytes(value);
    }

    [DllImport("/System/Library/Frameworks/Security.framework/Security")]
    static extern int SecKeychainAddGenericPassword(nint keychain, uint serviceLength, byte[] service, uint accountLength, byte[] account, uint length, byte[] value, nint item);

    [Fact]
    public void 讀取後刪除()
    {
        var value = Add("fake-value");
        Assert.Equal(value, Store.Load());
        Store.Delete();
        Assert.Null(Store.Load());
        Store.Delete();
    }

    [Fact]
    public void 不存在時回傳Null() => Assert.Null(Store.Load());
}
