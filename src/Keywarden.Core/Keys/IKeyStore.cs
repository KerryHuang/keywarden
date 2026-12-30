namespace Keywarden.Core.Keys;

/// <summary>系統金鑰中心；只存放解鎖用的資料金鑰，不存帳密。</summary>
public interface IKeyStore
{
    void Save(ReadOnlySpan<byte> key);
    /// <summary>找不到時回傳 null，其他錯誤拋 <see cref="KeyStoreException"/>。</summary>
    byte[]? Load();
    void Delete();
}

public sealed class KeyStoreException(string message, int code) : Exception(T("{0}（代碼 {1}）", message, code))
{
    public int Code => code;
}

public static class KeyStores
{
    public static IKeyStore ForCurrentPlatform(string service) =>
        OperatingSystem.IsWindows() ? new WindowsKeyStore(service)
        : OperatingSystem.IsMacOS() ? new MacKeyStore(service)
        : throw new PlatformNotSupportedException(T("只支援 Windows 與 macOS"));
}
