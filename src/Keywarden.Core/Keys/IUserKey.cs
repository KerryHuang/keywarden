using System.Security.Cryptography;

namespace Keywarden.Core.Keys;

/// <param name="None">確定這台電腦沒有設定或沒有裝置。</param>
/// <param name="Unavailable">暫時不能用，或無法判斷。</param>
public enum UserKeyStatus { Available, None, Unavailable }

public enum UserKeyError { Canceled, Lost, Unavailable }

public sealed class UserKeyException(UserKeyError error) : Exception(error switch
{
    UserKeyError.Canceled => T("沒有完成 {0} 驗證", UserKeys.Name),
    UserKeyError.Lost => T("{0} 解鎖已失效，請輸入主密碼", UserKeys.Name),
    _ => T("現在不能使用 {0}，請輸入主密碼", UserKeys.Name),
})
{
    public UserKeyError Error => error;
}

/// <param name="State">可以公開保存，之後用來取回同一個秘密。</param>
/// <param name="Secret">32 bytes，用完要清除。</param>
public sealed record UserKeySecret(byte[] State, byte[] Secret)
{
    public override string ToString() => nameof(UserKeySecret);
}

/// <summary>
/// 由系統硬體保護、使用者通過驗證才能使用的金鑰。
/// 建立與取得秘密會等使用者回應，不能在 UI 執行緒呼叫；失敗一律拋 <see cref="UserKeyException"/>。
/// </summary>
public interface IUserKey
{
    /// <summary>寫進檔案的平台名稱，別的平台的檔案不能使用。</summary>
    string Platform { get; }
    UserKeyStatus Status();
    /// <summary>取代既有的金鑰，並驗證一次以取得秘密。</summary>
    UserKeySecret Create(string reason, CancellationToken cancel);
    /// <summary>驗證後取回 <see cref="Create"/> 給出的同一個秘密。</summary>
    byte[] Derive(byte[] state, string reason, CancellationToken cancel);
    /// <summary>沒有金鑰時不做事。</summary>
    void Delete();
}

public static class UserKeys
{
    /// <summary>畫面上顯示的名稱。</summary>
    public static string Name => OperatingSystem.IsMacOS() ? "Touch ID" : "Windows Hello";

    /// <param name="name">硬體金鑰的名稱，不同的資料目錄各用各的。</param>
    public static IUserKey ForCurrentPlatform(string name) =>
        OperatingSystem.IsWindows() ? new WindowsHelloKey(name) : new NoUserKey();

    /// <summary>把硬體算出的值轉成 32 bytes 的秘密，並清除原值。</summary>
    internal static byte[] ToSecret(byte[] value)
    {
        try { return HKDF.DeriveKey(HashAlgorithmName.SHA256, value, 32, info: "keywarden-hello-1"u8.ToArray()); }
        finally { CryptographicOperations.ZeroMemory(value); }
    }
}

/// <summary>這個平台或這次執行沒有可用的硬體金鑰。</summary>
sealed class NoUserKey : IUserKey
{
    public string Platform => "none";
    public UserKeyStatus Status() => UserKeyStatus.None;
    public UserKeySecret Create(string reason, CancellationToken cancel) => throw new UserKeyException(UserKeyError.Unavailable);
    public byte[] Derive(byte[] state, string reason, CancellationToken cancel) => throw new UserKeyException(UserKeyError.Unavailable);
    public void Delete() { }
}
