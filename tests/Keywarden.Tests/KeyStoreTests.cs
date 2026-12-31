using System.Diagnostics;
using System.Text;
using Keywarden.Core.Keys;

namespace Keywarden.Tests;

/// <summary>
/// 直接使用本機真實的系統金鑰中心，名稱為測試專用且結束時刪除。
/// 程式只讀取與刪除 0.4.0 留下的項目，所以用系統工具建立。
/// </summary>
public sealed class KeyStoreTests : IDisposable
{
    readonly string _service = $"keywarden-test-{Guid.NewGuid():N}";
    IKeyStore Store => KeyStores.ForCurrentPlatform(_service);

    public void Dispose() => Store.Delete();

    byte[] Add(string value)
    {
        using var p = Process.Start(OperatingSystem.IsWindows()
            ? new ProcessStartInfo("cmdkey", [$"/generic:{_service}", "/user:keywarden", $"/pass:{value}"]) { CreateNoWindow = true, RedirectStandardOutput = true }
            : new ProcessStartInfo("/usr/bin/security", ["add-generic-password", "-A", "-s", _service, "-a", "keywarden", "-w", value]) { RedirectStandardOutput = true })!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
        return OperatingSystem.IsWindows() ? Encoding.Unicode.GetBytes(value) : Encoding.UTF8.GetBytes(value);
    }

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
