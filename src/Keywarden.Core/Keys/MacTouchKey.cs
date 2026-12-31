using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace Keywarden.Core.Keys;

/// <summary>
/// Secure Enclave 的 P-256 金鑰，每次使用都要 Touch ID 或登入密碼。系統不保管它，
/// 只給一段加密過的資料（blob），所以刪掉檔案就等於刪掉金鑰。
/// 系統呼叫在 macOS/touchid.swift，隨程式一起打包；沒有它時視為不支援。
/// </summary>
[SupportedOSPlatform("macos")]
sealed unsafe partial class MacTouchKey : IUserKey
{
    const string Library = "libkeywarden-touchid";
    const int MaxBlob = 4096, PeerSize = 65, SecretSize = 32, Ok = 0, Canceled = 1, Lost = 2;

    static readonly bool Exists = NativeLibrary.TryLoad(Library, typeof(MacTouchKey).Assembly, null, out _);

    public string Platform => "macos";

    public UserKeyStatus Status() => !Exists ? UserKeyStatus.None : kw_touch_status() switch { 0 => UserKeyStatus.Available, 1 => UserKeyStatus.None, _ => UserKeyStatus.Unavailable };

    public UserKeySecret Create(string reason, CancellationToken cancel)
    {
        CheckReady(cancel);
        var blob = new byte[MaxBlob];
        int length;
        fixed (byte* b = blob) Check(kw_touch_create(b, MaxBlob, &length));
        // 只留公鑰；私鑰丟掉之後，只有 Secure Enclave 算得出共享值
        using var peer = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var q = peer.ExportParameters(false).Q;
        var state = new byte[4 + length + PeerSize];
        BinaryPrimitives.WriteInt32LittleEndian(state, length);
        blob.AsSpan(0, length).CopyTo(state.AsSpan(4));
        state[4 + length] = 4; // 未壓縮格式
        q.X!.CopyTo(state, 4 + length + 1);
        q.Y!.CopyTo(state, 4 + length + 1 + 32);
        return new(state, Derive(state, reason, cancel));
    }

    public byte[] Derive(byte[] state, string reason, CancellationToken cancel)
    {
        CheckReady(cancel);
        var length = state.Length > 4 + PeerSize ? BinaryPrimitives.ReadInt32LittleEndian(state) : 0;
        if (length is <= 0 or > MaxBlob || state.Length != 4 + (long)length + PeerSize) throw new UserKeyException(UserKeyError.Lost);
        var shared = new byte[SecretSize];
        var context = kw_touch_new();
        try
        {
            // 離開區塊時會等進行中的取消結束，之後才釋放 context
            using (cancel.Register(() => kw_touch_cancel(context)))
                fixed (byte* s = state, output = shared) Check(kw_touch_agree(context, s + 4, length, s + 4 + length, reason, output));
        }
        finally { kw_touch_free(context); }
        return UserKeys.ToSecret(shared);
    }

    public void Delete() { }

    static void CheckReady(CancellationToken cancel)
    {
        if (cancel.IsCancellationRequested) throw new UserKeyException(UserKeyError.Canceled);
        if (!Exists) throw new UserKeyException(UserKeyError.Unavailable);
    }

    static void Check(int result)
    {
        if (result != Ok) throw new UserKeyException(result switch { Canceled => UserKeyError.Canceled, Lost => UserKeyError.Lost, _ => UserKeyError.Unavailable });
    }

    [LibraryImport(Library)] private static partial int kw_touch_status();
    [LibraryImport(Library)] private static partial int kw_touch_create(byte* blob, int capacity, int* length);
    [LibraryImport(Library)] private static partial nint kw_touch_new();
    [LibraryImport(Library)] private static partial void kw_touch_cancel(nint context);
    [LibraryImport(Library)] private static partial void kw_touch_free(nint context);
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)] private static partial int kw_touch_agree(nint context, byte* blob, int length, byte* peer, string reason, byte* shared);
}
